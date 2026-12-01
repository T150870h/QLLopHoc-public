# Chan doan ket noi MAY HOC SINH -> MAY GIAO VIEN. Chi dung ky tu ASCII trong file nay.
#   Chay thuong (khong can Administrator): chi doc va bao cao, luu ket qua ra Desktop (lophoc-chan-doan.txt).
#   -Install: duoc CaiDat-HocSinh goi sau khi cai; neu may khong thay may giao vien thi hoi dia chi IP may giao vien,
#             kiem tra roi luu vao cau hinh va khoi dong lai agent (can quyen Administrator).
param([switch]$Install, [int]$ListenSeconds = 10)
$ErrorActionPreference = "Continue"
$dir = Join-Path $env:ProgramFiles "LopHoc\Agent"
$cfgFile = Join-Path $dir "lophoc-agent.json"
$logFile = Join-Path $env:ProgramData "LopHoc\State\agent.log"
$report = New-Object System.Collections.Generic.List[string]
function Say([string]$t, [string]$c = "White") { Write-Host $t -ForegroundColor $c; $report.Add($t) }

function ConvertTo-Uint([string]$ip) { $b = ([System.Net.IPAddress]::Parse($ip)).GetAddressBytes(); [Array]::Reverse($b); return [BitConverter]::ToUInt32($b, 0) }
function Test-SameSubnet([string]$a, [string]$b, [int]$prefix) {
    if ($prefix -le 0) { return $false }
    $mask = [uint32]([math]::Pow(2, 32) - [math]::Pow(2, 32 - $prefix))
    return (((ConvertTo-Uint $a) -band $mask) -eq ((ConvertTo-Uint $b) -band $mask))
}
function Test-Tcp([string]$target, [int]$port, [int]$ms = 3000) {
    $c = New-Object System.Net.Sockets.TcpClient
    try {
        $ip = $target
        $parsed = $null
        if (-not [System.Net.IPAddress]::TryParse($target, [ref]$parsed)) {
            # Ten may: hoi Tailscale truoc (khong can MagicDNS), khong ra thi dung DNS.
            $ip = $null
            $tsExe = @("$env:ProgramFiles\Tailscale\tailscale.exe", "${env:ProgramFiles(x86)}\Tailscale\tailscale.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
            if ($tsExe) {
                try {
                    $j = (& $tsExe status --json 2>$null) | Out-String | ConvertFrom-Json
                    foreach ($p in $j.Peer.PSObject.Properties) {
                        $v = $p.Value
                        if (("$($v.HostName)" -ieq $target) -or ("$($v.DNSName)" -like "$target.*")) { $a = @($v.TailscaleIPs | Where-Object { $_ -notmatch ":" })[0]; if ($a) { $ip = $a; if ($v.Online) { break } } }
                    }
                } catch { }
            }
            if (-not $ip) { $ip = ([System.Net.Dns]::GetHostAddresses($target) | Where-Object { $_.AddressFamily -eq 'InterNetwork' } | Select-Object -First 1).ToString() }
        }
        $iar = $c.BeginConnect($ip, $port, $null, $null)
        if ($iar.AsyncWaitHandle.WaitOne($ms, $false) -and $c.Connected) { $c.EndConnect($iar); return "MO (ket noi duoc)" }
        return "KHONG ket noi duoc sau $ms ms (may giao vien tat, khac mang, hoac tuong lua chan cong $port)"
    } catch { return "LOI: " + $_.Exception.Message } finally { $c.Close() }
}

Say "=== CHAN DOAN KET NOI LOPHOC (may hoc sinh) - $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') ===" Cyan
Say "May: $env:COMPUTERNAME   Nguoi dung: $env:USERNAME"

# 1) Cau hinh (khong in ma lop)
$room = ""; $hosts = @(); $port = 47800; $dport = 47801
if (Test-Path $cfgFile) {
    try {
        $cfg = Get-Content $cfgFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $room = "$($cfg.Room)"
        $hosts = @(("$($cfg.TeacherHost)" -split '[,; ]+') | Where-Object { $_ })
        if ($cfg.TeacherPort) { $port = [int]$cfg.TeacherPort }
        if ($cfg.DiscoveryPort) { $dport = [int]$cfg.DiscoveryPort }
        Say "Cau hinh: Phong='$room'  May giao vien='$($hosts -join ', ')'  Cong TCP=$port  Cong tin hieu UDP=$dport  (ma lop dai $("$($cfg.ClassKey)".Length) ky tu, khong hien)"
    } catch { Say "KHONG doc duoc cau hinh $cfgFile : $($_.Exception.Message)" Red }
} else { Say "CHUA CAI: khong thay $cfgFile" Red }

# 2) Mang cua may nay
Say ""; Say "-- Mang cua may nay --" Cyan
$locals = @()
try {
    foreach ($n in (Get-NetIPConfiguration | Where-Object { $_.NetAdapter.Status -eq 'Up' -and $_.IPv4Address })) {
        foreach ($a in $n.IPv4Address) {
            if ($a.IPAddress -like "169.254.*") { continue }
            $gw = if ($n.IPv4DefaultGateway) { $n.IPv4DefaultGateway.NextHop } else { "(khong co)" }
            Say "  $($n.InterfaceAlias): $($a.IPAddress)/$($a.PrefixLength)   cong ra: $gw"
            $locals += [pscustomobject]@{ IP = $a.IPAddress; Prefix = [int]$a.PrefixLength; Name = $n.InterfaceAlias }
        }
    }
} catch { Say "  (khong doc duoc cau hinh mang: $($_.Exception.Message))" Yellow }
if ($locals.Count -eq 0) { Say "  CANH BAO: may nay chua co dia chi mang nao." Red }

# 2b) Tailscale (ket noi qua internet): tai khoan, mang, va co thay may giao vien theo ten khong
$tsExe2 = @("$env:ProgramFiles\Tailscale\tailscale.exe", "${env:ProgramFiles(x86)}\Tailscale\tailscale.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$nameHosts = @($hosts | Where-Object { -not [System.Net.IPAddress]::TryParse($_, [ref]$null) })
if ($tsExe2 -and ($hosts.Count -gt 0)) {
    Say ""; Say "-- Tailscale (ket noi qua internet) --" Cyan
    try {
        $tj = (& $tsExe2 status --json 2>$null) | Out-String | ConvertFrom-Json
        if ($tj.BackendState -ne "Running") { Say "  Tailscale KHONG chay / chua dang nhap (trang thai: $($tj.BackendState)). Chay lai CaiDat-HocSinh.bat." Red }
        else {
            $acct = ""; if ($tj.User -and $tj.Self.UserID) { $u = $tj.User.PSObject.Properties[("$($tj.Self.UserID)")]; if ($u) { $acct = "$($u.Value.LoginName)" } }
            Say "  Tai khoan: $acct   Mang: $($tj.CurrentTailnet.Name)"
            $expFile = Join-Path $dir "tailnet.txt"
            $peerNames = @($tj.Peer.PSObject.Properties | ForEach-Object { "$($_.Value.HostName)" })
            Say "  Thay $($peerNames.Count) may khac trong mang: $($peerNames -join ', ')"
            foreach ($nh in $nameHosts) {
                $hit = @($tj.Peer.PSObject.Properties | Where-Object { ("$($_.Value.HostName)" -ieq $nh) -or ("$($_.Value.DNSName)" -like "$nh.*") })
                if ($hit.Count -gt 0) { Say "  Thay may giao vien '$nh' trong mang Tailscale (online=$($hit[0].Value.Online))" Green }
                else { Say "  KHONG thay may '$nh' trong mang Tailscale '$($tj.CurrentTailnet.Name)'. May giao vien chua cai Tailscale, hoac dang nhap KHAC TAI KHOAN voi may nay." Red }
            }
        }
    } catch { Say "  (khong doc duoc trang thai Tailscale: $($_.Exception.Message))" Yellow }
} elseif ($hosts.Count -gt 0 -and -not $tsExe2) { Say ""; Say "-- Tailscale --" Cyan; Say "  CHUA cai Tailscale tren may nay, trong khi cau hinh tro toi '$($hosts -join ', ')'. Chay lai CaiDat-HocSinh.bat." Red }

# 3) Agent, tac vu, tuong lua
Say ""; Say "-- Agent tren may nay --" Cyan
$ap = Get-Process -Name "LopHoc.Agent" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($ap) { Say "  Agent DANG CHAY (bat dau luc $($ap.StartTime))" Green } else { Say "  Agent KHONG chay. (Se tu bat lai trong toi da 1 phut neu da cai; hoac dang xuat / dang nhap lai.)" Yellow }
foreach ($t in "LopHoc Agent", "LopHoc Updater") {
    $task = Get-ScheduledTask -TaskName $t -ErrorAction SilentlyContinue
    if ($task) { Say "  Tac vu '$t': $($task.State)" } else { Say "  Tac vu '$t': KHONG co" Yellow }
}
$rules = @(Get-NetFirewallRule -DisplayName "LopHoc Agent*" -ErrorAction SilentlyContinue)
if ($rules.Count -gt 0) { Say "  Tuong lua: co $($rules.Count) quy tac LopHoc Agent ($((($rules | Select-Object -ExpandProperty Enabled) -join ',')))" } else { Say "  Tuong lua: KHONG co quy tac cho phep nhan tin hieu UDP $dport" Yellow }

# 4) Nghe tin hieu cua may giao vien
Say ""; Say "-- Nghe tin hieu may giao vien trong mang ($ListenSeconds giay) --" Cyan
$heard = @{}
$u = $null
try {
    $u = New-Object System.Net.Sockets.UdpClient
    $u.Client.SetSocketOption([System.Net.Sockets.SocketOptionLevel]::Socket, [System.Net.Sockets.SocketOptionName]::ReuseAddress, $true)
    $u.Client.Bind((New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, $dport)))
    $u.Client.ReceiveTimeout = 1500
    $end = (Get-Date).AddSeconds($ListenSeconds)
    while ((Get-Date) -lt $end) {
        try {
            $ep = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, 0)
            $bytes = $u.Receive([ref]$ep)
            $parts = [System.Text.Encoding]::UTF8.GetString($bytes).Split('|')
            if ($parts.Length -ge 3 -and $parts[0] -eq "LOPHOC1") { $heard["$($parts[2])@$($ep.Address)"] = [pscustomobject]@{ Room = $parts[2]; IP = $ep.Address.ToString(); Port = [int]$parts[1] } }
        } catch { }
    }
} catch { Say "  Khong nghe duoc (cong UDP $dport dang bi chiem hoac bi chan): $($_.Exception.Message)" Yellow } finally { if ($u) { $u.Close() } }
$mine = @(); $others = @()
foreach ($h in $heard.Values) {
    $same = $false
    foreach ($l in $locals) { if (Test-SameSubnet $l.IP $h.IP $l.Prefix) { $same = $true } }
    $label = if ($h.Room) { $h.Room } else { "(khong ten)" }
    if (-not $room -or $h.Room -ieq $room) { $mine += $h; Say "  THAY may giao vien phong '$label' tai $($h.IP):$($h.Port)  $(if ($same) { '(cung dai mang)' } else { '(KHAC dai mang?)' })" Green }
    else { $others += $h; Say "  Thay may giao vien phong KHAC '$label' tai $($h.IP) (may nay thuoc phong '$room')" Yellow }
}
if ($heard.Count -eq 0) { Say "  KHONG nghe thay tin hieu nao. Nguyen nhan thuong gap: may giao vien chua mo chuong trinh; may giao vien o DAI MANG KHAC (vi du 192.168.1.x va 192.168.9.x); hoac mang chan broadcast (Wi-Fi co lap may)." Yellow }

# 5) Thu ket noi TCP toi cac dia chi co the
Say ""; Say "-- Thu ket noi TCP toi may giao vien (cong $port) --" Cyan
$targets = @()
foreach ($h in $hosts) { $targets += $h }
foreach ($m in $mine) { if ($targets -notcontains $m.IP) { $targets += $m.IP } }
$tcpOk = $false
foreach ($t in $targets) {
    $r = Test-Tcp $t $port
    $ok = $r -like "MO*"
    if ($ok) { $tcpOk = $true }
    Say "  $t : $r" $(if ($ok) { "Green" } else { "Yellow" })
}
if ($targets.Count -eq 0) { Say "  (chua co dia chi nao de thu: khong co TeacherHost va khong nghe thay tin hieu)" Yellow }

# 6) Nhat ky agent
Say ""; Say "-- Nhat ky agent (cuoi) --" Cyan
if (Test-Path $logFile) { Get-Content $logFile -Tail 15 -ErrorAction SilentlyContinue | ForEach-Object { Say "  $_" } } else { Say "  (chua co $logFile)" }
$logText = if (Test-Path $logFile) { (Get-Content $logFile -Tail 40 -ErrorAction SilentlyContinue) -join "`n" } else { "" }

# 7) Ket luan
Say ""; Say "-- KET LUAN --" Cyan
if (-not (Test-Path $cfgFile)) { Say "Chua cai agent tren may nay. Chay CaiDat-HocSinh.bat (Run as administrator)." Red }
elseif ($logText -match "SAI MA LOP") { Say "SAI MA LOP: may giao vien tra loi nhung khac ma lop. Ban dang cai nham bo cai (phong khac) hoac may giao vien dung bo cai khac. Cai lai dung bo cai cua phong nay cho CA may giao vien va may hoc sinh." Red }
elseif ($tcpOk -and $ap) { Say "Mang OK va agent dang chay. Neu may giao vien chua hien o may nay: doi toi 1 phut, hoac kiem tra tuong lua tren MAY GIAO VIEN (cong TCP $port)." Green }
elseif ($tcpOk -and -not $ap) { Say "Mang OK nhung agent KHONG chay. Dang xuat roi dang nhap lai, hoac chay lai CaiDat-HocSinh.bat." Yellow }
elseif ($others.Count -gt 0 -and $mine.Count -eq 0) { Say "Chi thay may giao vien PHONG KHAC. Co the ban cai nham bo cai: may nay phai dung bo cai cua phong '$room'." Yellow }
elseif ($mine.Count -gt 0 -and -not $tcpOk) { Say "Thay tin hieu may giao vien phong '$room' nhung KHONG vao duoc cong TCP $port. Nguyen nhan hay gap nhat: TUONG LUA tren MAY GIAO VIEN dang chan (hop thoai Windows Security 'Allow access' da bi bo qua / bam Cancel). Tren MAY GIAO VIEN chay lai CaiDat-GiaoVien.bat bang quyen Administrator (script se go quy tac chan va mo cong $port), roi thu lai." Red }
elseif ($heard.Count -eq 0 -and $hosts.Count -eq 0) { Say "KHONG thay may giao vien: tin hieu tu tim khong toi duoc may nay. Neu may giao vien o dai mang khac / mang chan broadcast thi PHAI nhap dia chi IP may giao vien (xem tren thanh trang thai cua chuong trinh giao vien). Chay lai CaiDat-HocSinh.bat va nhap IP khi duoc hoi." Red }
else { Say "Co dia chi may giao vien nhung KHONG ket noi duoc cong $port. Kiem tra: may giao vien dang bat chuong trinh; dung IP; tuong lua may giao vien cho phep cong TCP $port; hai may thong mang voi nhau (ping)." Red }

# 8) Che do cai dat: hoi IP may giao vien khi khong thay
if ($Install -and -not $tcpOk -and $mine.Count -eq 0 -and (Test-Path $cfgFile)) {
    Say ""
    Write-Host "May nay CHUA thay may giao vien. Neu biet dia chi IP may giao vien (hien o thanh trang thai cua chuong trinh giao vien, vi du 192.168.1.103)," -ForegroundColor Cyan
    Write-Host "hay nhap vao day de may hoc sinh ket noi thang toi do. De trong + Enter neu muon bo qua." -ForegroundColor Cyan
    $ans = (Read-Host "IP may giao vien").Trim()
    if ($ans -match '^[A-Za-z0-9.\-]+$') {
        $r = Test-Tcp $ans $port
        Say "  $ans : $r" $(if ($r -like "MO*") { "Green" } else { "Yellow" })
        $save = $true
        if ($r -notlike "MO*") { $y = (Read-Host "Chua ket noi duoc toi $ans. Van luu dia chi nay? (Enter = co, N = khong)").Trim(); if ($y -match '^[nN]') { $save = $false } }
        if ($save) {
            try {
                $cfg = Get-Content $cfgFile -Raw -Encoding UTF8 | ConvertFrom-Json
                $list = @(("$($cfg.TeacherHost)" -split '[,; ]+') | Where-Object { $_ }) + $ans | Select-Object -Unique
                $cfg.TeacherHost = ($list -join ", ")
                $cfg | ConvertTo-Json | Set-Content -Path $cfgFile -Encoding UTF8
                Get-Process -Name "LopHoc.Agent" -ErrorAction SilentlyContinue | Stop-Process -Force
                Start-Sleep -Seconds 1
                Start-ScheduledTask -TaskName "LopHoc Agent" -ErrorAction SilentlyContinue
                Say "  Da luu may giao vien '$($cfg.TeacherHost)' va khoi dong lai agent." Green
            } catch { Say "  LOI khi luu cau hinh: $($_.Exception.Message)" Red }
        }
    } elseif ($ans) { Say "  Dia chi khong hop le (chi gom chu, so, dau cham, gach noi): $ans" Yellow }
}

try {
    $desk = [Environment]::GetFolderPath("Desktop")
    $file = Join-Path $desk "lophoc-chan-doan.txt"
    $report | Set-Content -Path $file -Encoding UTF8
    Write-Host ""; Write-Host "Da luu bao cao: $file  (gui file nay neu can ho tro)" -ForegroundColor Gray
} catch { }
if ($Install) {
    # Ma thoat cho CaiDat-HocSinh: 0 = may nay thay va ket noi duoc may giao vien; 1 = chua (giu cua so de doc bao cao).
    $final = $tcpOk
    if (-not $final -and (Test-Path $cfgFile)) {
        try { $c2 = Get-Content $cfgFile -Raw -Encoding UTF8 | ConvertFrom-Json; if (@(("$($c2.TeacherHost)" -split '[,; ]+') | Where-Object { $_ }).Count -gt $hosts.Count) { $final = $true } } catch { }
    }
    if ($final) { exit 0 } else { exit 1 }
} else { Read-Host "Nhan Enter de dong" }
