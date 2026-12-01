# Cài agent LopHoc lên MÁY HỌC SINH (Windows 10/11). Cần quyền Administrator.
# Cách dùng nhanh: nhấp đúp CaiDat-HocSinh.bat
# Nâng cao:  powershell -ExecutionPolicy Bypass -File install-agent.ps1 -ClassKey "ma-lop" [-Room "P201"] [-TeacherHost 192.168.1.10] [-DisableTaskManager]
param(
    [string]$ClassKey = "",
    [string]$Room = "",
    [string]$TeacherHost = "",
    [string]$TailscaleAuthKey = "",
    [switch]$SkipTailscale,
    [switch]$DisableTaskManager
)
$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argList = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"")
    if ($ClassKey) { $argList += @("-ClassKey", "`"$ClassKey`"") }
    if ($Room) { $argList += @("-Room", "`"$Room`"") }
    if ($TeacherHost) { $argList += @("-TeacherHost", "`"$TeacherHost`"") }
    if ($TailscaleAuthKey) { $argList += @("-TailscaleAuthKey", "`"$TailscaleAuthKey`"") }
    if ($SkipTailscale) { $argList += "-SkipTailscale" }
    if ($DisableTaskManager) { $argList += "-DisableTaskManager" }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
    exit
}

$src  = $PSScriptRoot
$dest = Join-Path $env:ProgramFiles "LopHoc\Agent"
$exe  = Join-Path $dest "LopHoc.Agent.exe"
$taskName = "LopHoc Agent"

Write-Host "== Cai dat LopHoc Agent vao $dest ==" -ForegroundColor Cyan

# Đọc cấu hình mẫu trong thư mục cài đặt (nếu có)
$cfg = [ordered]@{ ClassKey = "doi-ma-lop-nay"; Room = ""; TeacherHost = "" }
$srcCfg = Join-Path $src "lophoc-agent.json"
if (Test-Path $srcCfg) {
    $j = Get-Content $srcCfg -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($p in $j.PSObject.Properties) { $cfg[$p.Name] = $p.Value }
}
if ($ClassKey) { $cfg.ClassKey = $ClassKey }
if ($Room) { $cfg.Room = $Room }
if ($TeacherHost) { $cfg.TeacherHost = $TeacherHost }
while ($cfg.ClassKey -eq "doi-ma-lop-nay" -or "$($cfg.ClassKey)".Length -lt 6) {
    $cfg.ClassKey = Read-Host "Nhap MA LOP (giong tren may giao vien, it nhat 6 ky tu)"
}

# Cho biet ro bo cai nay thuoc PHONG NAO, va canh bao neu may dang thuoc phong khac (tranh cai nham bo cai).
$roomLabel = if ($cfg.Room) { "$($cfg.Room)" } else { "(khong dat ten phong)" }
Write-Host ""
Write-Host "================================================================" -ForegroundColor Cyan
Write-Host "  BO CAI NAY DANH CHO PHONG:  $roomLabel" -ForegroundColor Cyan
Write-Host "================================================================" -ForegroundColor Cyan
$oldCfgFile = Join-Path $dest "lophoc-agent.json"
if (Test-Path $oldCfgFile) {
    try {
        $old = Get-Content $oldCfgFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $oldRoom = "$($old.Room)"
        $sameKey = ("$($old.ClassKey)" -ceq "$($cfg.ClassKey)")
        if ($oldRoom -ne "$($cfg.Room)" -or -not $sameKey) {
            Write-Host "CHU Y: may nay DA cai LopHoc truoc do, thuoc phong '$(if ($oldRoom) { $oldRoom } else { 'khong ten' })'." -ForegroundColor Yellow
            Write-Host "       Bo cai moi (phong '$roomLabel') se THAY THE cau hinh cu; may se roi phong cu va vao phong '$roomLabel'." -ForegroundColor Yellow
            [void](Read-Host "Dung phong chua? Nhan Enter de tiep tuc, hoac dong cua so nay de huy")
        }
    } catch { }
}

# Dừng bản cũ
# Go cac tac vu tu khoi dong lai TRUOC khi dung agent. Neu de tac vu cu (chay lai moi phut) song den cuoi script, no co the bat
# agent len giua luc dang chep file, khi file cau hinh moi chua duoc ghi -> may chay tiep voi cau hinh CU (sai phong / sai ma lop).
Unregister-ScheduledTask -TaskName "LopHoc Updater" -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
Get-Process -Name "LopHoc.Agent" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

New-Item -ItemType Directory -Force -Path $dest | Out-Null
Copy-Item (Join-Path $src "LopHoc.Agent.exe") $dest -Force
$cfg | ConvertTo-Json | Set-Content -Path (Join-Path $dest "lophoc-agent.json") -Encoding UTF8

# Cap nhat tu dong tu may giao vien: script cap nhat chay bang quyen he thong; agent (quyen hoc sinh) chi dat ban moi vao thu muc tam.
# Hoc sinh co the ghi vao thu muc tam, nhung ban gia bi loai vi sai chu ky (khoa rieng khong nam tren may hoc sinh).
$updScript = Join-Path $dest "LopHocUpdater.ps1"
$updSrc = Join-Path $src "LopHocUpdater.ps1"
if (Test-Path $updSrc) {
    Copy-Item $updSrc $updScript -Force
    $diagSrc = Join-Path $src "chan-doan-hocsinh.ps1"
    if (Test-Path $diagSrc) { Copy-Item $diagSrc $dest -Force }
    $data = Join-Path $env:ProgramData "LopHoc"
    foreach ($n in "Update", "State") {
        $dir = Join-Path $data $n
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        & icacls $dir /grant "*S-1-5-32-545:(OI)(CI)M" | Out-Null   # nhom Users
    }
}

# Tường lửa: cho phép nhận "đèn hiệu" UDP từ máy giáo viên
# Go cac quy tac CHAN (Block) Windows tu tao khi nguoi dung bam Cancel / bo qua hop thoai "Allow access" cho LopHoc. Quy tac Block luon
# thang quy tac Allow, nen chi can mot lan lo tay la may khong nhan ket noi nua du da cai dung.
try {
    $removed = 0
    foreach ($f in @(Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | Where-Object { $_.Program -like "*lophoc*" })) {
        $r = $f | Get-NetFirewallRule -ErrorAction SilentlyContinue
        if ($r -and $r.Action -eq "Block") { $r | Remove-NetFirewallRule -ErrorAction SilentlyContinue; $removed++ }
    }
    if ($removed -gt 0) { Write-Host "Da go $removed quy tac tuong lua dang CHAN LopHoc." -ForegroundColor Yellow }
} catch { }
Get-NetFirewallRule -DisplayName "LopHoc Agent*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName "LopHoc Agent (UDP tim may giao vien)" -Direction Inbound -Program $exe `
    -Protocol UDP -LocalPort 47801 -Action Allow -Profile Any | Out-Null
New-NetFirewallRule -DisplayName "LopHoc Agent (UDP 47801, moi duong dan)" -Direction Inbound `
    -Protocol UDP -LocalPort 47801 -Action Allow -Profile Any | Out-Null

# Tác vụ tự chạy khi học sinh đăng nhập, và tự bật lại mỗi phút nếu bị tắt.
$action   = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $dest
$atLogon  = New-ScheduledTaskTrigger -AtLogOn
$everyMin = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1)
$principal = New-ScheduledTaskPrincipal -GroupId "S-1-5-32-545" -RunLevel Limited   # nhóm Users (mọi người dùng)
$settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Seconds 0) `
    -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger @($atLogon, $everyMin) -Principal $principal -Settings $settings | Out-Null

if (Test-Path $updScript) {
    $updAction    = New-ScheduledTaskAction -Execute "powershell.exe" -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$updScript`""
    $updTrigger   = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1)
    $updPrincipal = New-ScheduledTaskPrincipal -UserId "SYSTEM" -LogonType ServiceAccount -RunLevel Highest
    $updSettings  = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 10) `
        -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
    Unregister-ScheduledTask -TaskName "LopHoc Updater" -Confirm:$false -ErrorAction SilentlyContinue
    Register-ScheduledTask -TaskName "LopHoc Updater" -Action $updAction -Trigger $updTrigger -Principal $updPrincipal -Settings $updSettings | Out-Null
}

if ($DisableTaskManager) {
    # Áp dụng cho mọi tài khoản trên máy, kể cả admin. Gỡ bằng uninstall-agent.ps1
    New-Item -Path "HKLM:\Software\Microsoft\Windows\CurrentVersion\Policies\System" -Force | Out-Null
    Set-ItemProperty -Path "HKLM:\Software\Microsoft\Windows\CurrentVersion\Policies\System" -Name DisableTaskMgr -Value 1 -Type DWord
    Write-Host "Da tat Task Manager tren may nay." -ForegroundColor Yellow
}

# Dung het agent con song (neu co) de chac chan agent khoi dong lai bang cau hinh MOI vua ghi; tac vu dat IgnoreNew nen neu
# mot agent cu van chay thi Start-ScheduledTask se khong lam gi.
Get-Process -Name "LopHoc.Agent" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1
Start-ScheduledTask -TaskName $taskName
# Xac nhan agent dang chay la agent MOI: tien trinh phai bat dau SAU khi file cau hinh duoc ghi.
$cfgWritten = (Get-Item (Join-Path $dest "lophoc-agent.json")).LastWriteTime
$agentOk = $false
foreach ($i in 1..10) {
    Start-Sleep -Seconds 1
    $ap = Get-Process -Name "LopHoc.Agent" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($ap -and $ap.StartTime -ge $cfgWritten) { $agentOk = $true; break }
}
if (-not $agentOk) {
    Write-Host "CANH BAO: chua thay agent moi chay. Hay khoi dong lai may nay hoac chay lai CaiDat-HocSinh.bat." -ForegroundColor Yellow
}
Write-Host "Xong! Agent dang chay (bieu tuong khien o goc phai thanh tac vu)." -ForegroundColor Green
Write-Host "Phong: $roomLabel   May GV: $(if ($cfg.TeacherHost) { $cfg.TeacherHost } else { 'tu tim trong mang LAN' })   (ma lop da luu, khong hien tren man hinh)"

# Điều khiển qua internet: cài Tailscale và nối vào mạng riêng của lớp (chỉ khi có chỉ định máy giáo viên).
$warn = $false
if ($cfg.TeacherHost -and -not $SkipTailscale) {
    try {
        . (Join-Path $src "tailscale-helper.ps1")
        if (-not $TailscaleAuthKey) {
            $keyFile = Join-Path $src "tailscale-authkey.txt"   # chỉ đọc từ USB, không chép vào máy
            if (Test-Path $keyFile) { $TailscaleAuthKey = (Get-Content $keyFile -Raw).Trim() }
        }
        $ts = Install-TailscaleIfMissing $src
        $ip = Connect-Tailscale $ts $TailscaleAuthKey
        Write-Host "Tailscale da ket noi, IP cua may: $ip" -ForegroundColor Green
        # Dung MANG Tailscale cua lop chua? May hoc sinh da dang nhap Tailscale bang tai khoan khac thi lenh dang nhap bang auth key
        # o tren bi bo qua va may nam o mang khac -> khong thay may giao vien. Phat hien va chuyen sang dung mang bang auth key.
        $expectedFile = Join-Path $src "tailnet.txt"
        $expected = if (Test-Path $expectedFile) { (Get-Content $expectedFile -Raw).Trim() } else { "" }
        if (-not (Show-TailscaleAccount $ts $expected) -and $expected -and $TailscaleAuthKey) {
            Write-Host "Chuyen may nay sang mang '$expected' bang auth key..." -ForegroundColor Yellow
            $oldEap = $ErrorActionPreference; $ErrorActionPreference = "Continue"
            try { & $ts up "--auth-key=$TailscaleAuthKey" --unattended --force-reauth --timeout=60s | Out-Null } finally { $ErrorActionPreference = $oldEap }
            Start-Sleep -Seconds 3
            [void](Show-TailscaleAccount $ts $expected)
        }
        # TeacherHost co the la nhieu dia chi (IP hoac TEN may Tailscale). Thu tung dia chi; chi can mot dia chi ket noi duoc la dat.
        $seen = $false; $okHost = ""; $okIp = ""
        foreach ($h in @(("$($cfg.TeacherHost)" -split "[,; ]+") | Where-Object { $_ })) {
            $target = Resolve-LopHocHost $h $ts
            if (-not $target) { Write-Host "  '$h' : chua thay trong mang Tailscale (may giao vien chua cai / chua bat Tailscale / khac tai khoan?)" -ForegroundColor Yellow; continue }
            $t = Test-NetConnection -ComputerName $target -Port $cfg.TeacherPort -WarningAction SilentlyContinue
            if ($t.TcpTestSucceeded) { Write-Host "Da thay may giao vien '$h' ($target)." -ForegroundColor Green; $seen = $true; $okHost = $h; $okIp = $target; break }
            Write-Host "  '$h' ($target) : chua vao duoc cong $($cfg.TeacherPort) (may giao vien chua mo chuong trinh, hoac tuong lua)." -ForegroundColor Yellow
        }
        # Thay may giao vien theo TEN thi luu them IP Tailscale cua no lam dia chi du phong (IP Tailscale khong doi): neu sau nay
        # agent (quyen hoc sinh) khong doc duoc danh sach may cua Tailscale thi van ket noi duoc bang IP.
        if ($seen -and $okHost -ne $okIp) {
            try {
                $c2 = Get-Content (Join-Path $dest "lophoc-agent.json") -Raw -Encoding UTF8 | ConvertFrom-Json
                $list = @(("$($c2.TeacherHost)" -split "[,; ]+") | Where-Object { $_ })
                if ($list -notcontains $okIp) {
                    $c2.TeacherHost = (($list + $okIp) -join ", ")
                    $c2 | ConvertTo-Json | Set-Content -Path (Join-Path $dest "lophoc-agent.json") -Encoding UTF8
                    Get-Process -Name "LopHoc.Agent" -ErrorAction SilentlyContinue | Stop-Process -Force
                    Start-Sleep -Seconds 1
                    Start-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
                    Write-Host "Da luu them dia chi du phong $okIp." -ForegroundColor Gray
                }
            } catch { }
        }
        if (-not $seen) {
            Write-Host "CHUA thay may giao vien. Kiem tra: may giao vien da cai + dang nhap Tailscale CUNG tai khoan va dang mo chuong trinh LopHoc." -ForegroundColor Yellow
            $warn = $true
        }
    } catch {
        Write-Host "LOI Tailscale: $($_.Exception.Message)" -ForegroundColor Red
        Write-Host "Agent da duoc cai, nhung may chua noi duoc toi may giao vien. Cai Tailscale thu cong roi chay lai." -ForegroundColor Yellow
        $warn = $true
    }
}
# Chan doan: may nay co thay may giao vien DUNG PHONG khong, thu ket noi TCP, va neu khong thay thi hoi IP may giao vien.
# (Qua Tailscale thi da kiem tra o tren.) Bao cao luu tren Desktop: lophoc-chan-doan.txt
$diag = Join-Path $src "chan-doan-hocsinh.ps1"
if (Test-Path $diag) {
    Write-Host ""
    Write-Host "Dang kiem tra ket noi toi may giao vien (khoang 10 giay)..." -ForegroundColor Cyan
    try {
        & $diag -Install
        if ($LASTEXITCODE -ne 0) { $warn = $true }   # chan doan thay van de: giu cua so de nguoi cai doc ket qua
    } catch { Write-Host "Khong chay duoc chan doan: $($_.Exception.Message)" -ForegroundColor Yellow; $warn = $true }
}
if ($warn) { Read-Host "Nhan Enter de dong" } else { Start-Sleep -Seconds 4 }
