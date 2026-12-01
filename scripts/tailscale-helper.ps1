# Ham dung chung cho install-agent.ps1 va install-teacher.ps1: cai Tailscale va noi vao mang rieng cua lop.
# Chi dung ky tu ASCII de PowerShell 5.1 doc dung ma hoa.

function Get-TailscaleExe {
    foreach ($p in "$env:ProgramFiles\Tailscale\tailscale.exe", "${env:ProgramFiles(x86)}\Tailscale\tailscale.exe") {
        if (Test-Path $p) { return $p }
    }
    return $null
}

# Tra ve IP Tailscale (100.x.y.z) neu may dang ket noi, nguoc lai tra ve $null.
function Get-TailscaleIp([string]$Ts) {
    $old = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    try {
        $out = & $Ts ip -4 2>$null
        if ($LASTEXITCODE -eq 0 -and $out) { return ("$($out | Select-Object -First 1)").Trim() }
        return $null
    } catch { return $null } finally { $ErrorActionPreference = $old }
}

# Cai Tailscale neu chua co. Uu tien file tailscale-setup.msi nam canh script (khong can mang), neu khong co thi tai ve.
function Install-TailscaleIfMissing([string]$Dir) {
    $ts = Get-TailscaleExe
    if ($ts) { return $ts }

    $msi = Join-Path $Dir "tailscale-setup.msi"
    if (-not (Test-Path $msi)) {
        Write-Host "Dang tai Tailscale (khoang 40 MB)..."
        $msi = Join-Path $env:TEMP "tailscale-setup.msi"
        Invoke-WebRequest "https://pkgs.tailscale.com/stable/tailscale-setup-latest-amd64.msi" -OutFile $msi -UseBasicParsing
    }
    $sig = Get-AuthenticodeSignature $msi
    if ($sig.Status -ne "Valid" -or "$($sig.SignerCertificate.Subject)" -notmatch "Tailscale") {
        throw "File cai Tailscale khong co chu ky so hop le, khong cai."
    }
    Write-Host "Dang cai Tailscale..."
    $p = Start-Process msiexec.exe -ArgumentList "/i `"$msi`" /qn /norestart TS_UNATTENDEDMODE=always" -Wait -PassThru
    if ($p.ExitCode -notin 0, 3010) { throw "Cai Tailscale loi (ma $($p.ExitCode))." }
    $ts = Get-TailscaleExe
    if (-not $ts) { throw "Cai xong nhung khong tim thay tailscale.exe." }
    return $ts
}

# Dang nhap Tailscale. Co AuthKey thi tu dong (may hoc sinh); khong co thi mo trinh duyet de dang nhap (may giao vien).
# Tra ve IP Tailscale cua may nay.
function Connect-Tailscale([string]$Ts, [string]$AuthKey, [string]$Hostname = "") {
    $ip = Get-TailscaleIp $Ts
    if ($ip) { Set-TailscaleHostname $Ts $Hostname; return $ip }

    $old = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    try {
        for ($i = 0; $i -lt 6 -and -not $ip; $i++) {       # dich vu moi cai can vai giay de san sang
            $extra = @(); if ($Hostname) { $extra += "--hostname=$Hostname" }
            if ($AuthKey) { & $Ts up "--auth-key=$AuthKey" --unattended --timeout=30s @extra | Out-Null }
            else { & $Ts up --unattended --timeout=300s @extra }
            $ip = Get-TailscaleIp $Ts
            if (-not $ip) { Start-Sleep -Seconds 5 }
        }
    } finally { $ErrorActionPreference = $old }
    if (-not $ip) { throw "Tailscale chua ket noi duoc (kiem tra auth key / mang internet)." }
    Set-TailscaleHostname $Ts $Hostname
    return $ip
}

# Dat TEN MAY trong Tailscale (vi du lophoc-gv-p2) de may hoc sinh tim may giao vien theo ten, khong can biet truoc IP. Loi thi bo qua.
function Set-TailscaleHostname([string]$Ts, [string]$Hostname) {
    if (-not $Hostname) { return }
    $old = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    try { & $Ts set "--hostname=$Hostname" 2>$null | Out-Null } catch { } finally { $ErrorActionPreference = $old }
}

# Doi ten may (hoac IP) thanh IP de thu ket noi: IP thi giu nguyen; ten thi hoi Tailscale truoc (khong can MagicDNS), roi moi dung DNS.
function Resolve-LopHocHost([string]$Name, [string]$Ts) {
    $parsed = $null
    if ([System.Net.IPAddress]::TryParse($Name, [ref]$parsed)) { return $Name }
    if ($Ts) {
        try {
            $j = (& $Ts status --json 2>$null) | Out-String | ConvertFrom-Json
            $best = $null
            foreach ($p in $j.Peer.PSObject.Properties) {
                $v = $p.Value
                if (("$($v.HostName)" -ieq $Name) -or ("$($v.DNSName)" -like "$Name.*")) {
                    $a = @($v.TailscaleIPs | Where-Object { $_ -notmatch ":" })[0]
                    if ($a) { if ($v.Online) { return $a } elseif (-not $best) { $best = $a } }
                }
            }
            if ($best) { return $best }
        } catch { }
    }
    try { return ([System.Net.Dns]::GetHostAddresses($Name) | Where-Object { $_.AddressFamily -eq "InterNetwork" } | Select-Object -First 1).ToString() } catch { return $null }
}

# Thong tin tai khoan / mang Tailscale dang dung tren may nay: @{ Tailnet = "t150870h.github"; Account = "T150870h@github"; Peers = @("ten may", ...) }.
# Tra ve $null neu Tailscale chua ket noi. Dung de phat hien dang nhap NHAM TAI KHOAN (hai tai khoan = hai mang rieng, khong thay nhau).
function Get-TailscaleInfo([string]$Ts) {
    try {
        $j = (& $Ts status --json 2>$null) | Out-String | ConvertFrom-Json
        if ($j.BackendState -ne "Running") { return $null }
        $acct = ""
        if ($j.User -and $j.Self.UserID) { $u = $j.User.PSObject.Properties[("$($j.Self.UserID)")]; if ($u) { $acct = "$($u.Value.LoginName)" } }
        $peers = @($j.Peer.PSObject.Properties | ForEach-Object { "$($_.Value.HostName)" })
        return @{ Tailnet = "$($j.CurrentTailnet.Name)"; Account = $acct; Peers = $peers }
    } catch { return $null }
}

# In tai khoan Tailscale cua may nay va so sanh voi mang mong doi (doc tu tailnet.txt do build.ps1 ghi). Tra ve $true neu khop / khong co gi de so sanh.
function Show-TailscaleAccount([string]$Ts, [string]$ExpectedTailnet) {
    $info = Get-TailscaleInfo $Ts
    if (-not $info) { Write-Host "Tailscale chua ket noi." -ForegroundColor Yellow; return $false }
    Write-Host "Tai khoan Tailscale cua may nay: $($info.Account)   (mang: $($info.Tailnet))" -ForegroundColor Cyan
    if ($ExpectedTailnet -and ($info.Tailnet -ine $ExpectedTailnet)) {
        Write-Host "CANH BAO: may nay dang o mang Tailscale '$($info.Tailnet)', KHAC mang cua lop ('$ExpectedTailnet')." -ForegroundColor Red
        Write-Host "          Hai mang khac nhau khong thay nhau, nen may hoc sinh se khong tim thay may giao vien." -ForegroundColor Red
        return $false
    }
    return $true
}
