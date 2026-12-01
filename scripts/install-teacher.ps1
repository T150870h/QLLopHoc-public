# Cài ứng dụng giáo viên LopHoc. Cần quyền Administrator (để mở tường lửa).
param([string]$ClassKey = "", [string]$Room = "", [switch]$SkipTailscale)
$ErrorActionPreference = "Stop"
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argList = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"")
    if ($ClassKey) { $argList += @("-ClassKey", "`"$ClassKey`"") }
    if ($Room) { $argList += @("-Room", "`"$Room`"") }
    if ($SkipTailscale) { $argList += "-SkipTailscale" }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
    exit
}

$src  = $PSScriptRoot
$dest = "C:\LopHoc\GiaoVien"     # thư mục ghi được, để ứng dụng lưu cài đặt
$exe  = Join-Path $dest "LopHoc.Teacher.exe"

$cfg = [ordered]@{ ClassKey = "doi-ma-lop-nay"; Room = "" }
$srcCfg = Join-Path $src "lophoc-teacher.json"
if (Test-Path $srcCfg) {
    $j = Get-Content $srcCfg -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($p in $j.PSObject.Properties) { $cfg[$p.Name] = $p.Value }
}
if ($ClassKey) { $cfg.ClassKey = $ClassKey }
if ($Room) { $cfg.Room = $Room }
Write-Host ""
Write-Host "================================================================" -ForegroundColor Cyan
Write-Host "  CAI MAY GIAO VIEN CHO PHONG:  $(if ($cfg.Room) { $cfg.Room } else { '(khong dat ten phong)' })" -ForegroundColor Cyan
Write-Host "================================================================" -ForegroundColor Cyan
while ($cfg.ClassKey -eq "doi-ma-lop-nay" -or "$($cfg.ClassKey)".Length -lt 6) {
    $cfg.ClassKey = Read-Host "Dat MA LOP (it nhat 6 ky tu, dung chung cho may hoc sinh)"
}

Get-Process -Name "LopHoc.Teacher" -ErrorAction SilentlyContinue | Stop-Process -Force
New-Item -ItemType Directory -Force -Path $dest | Out-Null
Copy-Item (Join-Path $src "LopHoc.Teacher.exe") $dest -Force
$cfg | ConvertTo-Json | Set-Content -Path (Join-Path $dest "lophoc-teacher.json") -Encoding UTF8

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
Get-NetFirewallRule -DisplayName "LopHoc Giao vien*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName "LopHoc Giao vien (TCP 47800)" -Direction Inbound -Program $exe `
    -Protocol TCP -LocalPort 47800 -Action Allow -Profile Any | Out-Null
# Quy tac theo CONG (khong gan voi duong dan file): neu nguoi dung mo chuong trinh tu thu muc khac thi quy tac theo duong dan o tren
# khong khop va Windows chan ket noi tu may hoc sinh.
New-NetFirewallRule -DisplayName "LopHoc Giao vien (cong 47800, moi duong dan)" -Direction Inbound `
    -Protocol TCP -LocalPort 47800 -Action Allow -Profile Any | Out-Null

$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath("CommonDesktopDirectory")) "LopHoc Giao vien.lnk"))
$lnk.TargetPath = $exe
$lnk.WorkingDirectory = $dest
$lnk.Save()

Write-Host "Xong! Mo 'LopHoc Giao vien' tren Desktop. Phong: $(if ($cfg.Room) { $cfg.Room } else { '(khong dat ten phong)' })" -ForegroundColor Green
try {
    $ips = @(Get-NetIPAddress -AddressFamily IPv4 -ErrorAction Stop | Where-Object { $_.IPAddress -notlike "169.254.*" -and $_.IPAddress -ne "127.0.0.1" } | ForEach-Object { "$($_.IPAddress) ($($_.InterfaceAlias))" })
    Write-Host ""
    Write-Host "Dia chi cua MAY GIAO VIEN nay (cong 47800):" -ForegroundColor Cyan
    foreach ($i in $ips) { Write-Host "   $i" -ForegroundColor Cyan }
    Write-Host "May hoc sinh CUNG DAI MANG se tu tim thay. Neu may hoc sinh o dai mang khac (hoac mang chan broadcast), khi cai may hoc sinh" -ForegroundColor Cyan
    Write-Host "hay nhap dia chi o tren (cung hien tren thanh trang thai chuong trinh giao vien)." -ForegroundColor Cyan
} catch { }

# Điều khiển qua internet: cài Tailscale, đăng nhập (mở trình duyệt) và cho biết IP để điền vào bản cài máy học sinh.
if (-not $SkipTailscale) {
    try {
        . (Join-Path $src "tailscale-helper.ps1")
        $ts = Install-TailscaleIfMissing $src
        Write-Host "Dang nhap Tailscale: lam theo duong dan / cua so trinh duyet vua hien ra..." -ForegroundColor Cyan
        # Dat TEN MAY Tailscale co dinh theo phong (vi du lophoc-gv-p2): may hoc sinh tim may giao vien theo TEN nay, nen bo cai hoc sinh
        # khong can biet truoc IP may giao vien, va khong hong khi IP Tailscale doi.
        $tsName = if ($cfg.Room) { "lophoc-gv-" + (("$($cfg.Room)").ToLower() -replace "[^a-z0-9]", "") } else { "" }
        $ip = Connect-Tailscale $ts "" $tsName
        Write-Host ""
        Write-Host "================================================================" -ForegroundColor Green
        Write-Host " IP Tailscale cua may giao vien:  $ip" -ForegroundColor Green
        if ($tsName) { Write-Host " Ten may trong Tailscale:         $tsName   (may hoc sinh tim theo ten nay)" -ForegroundColor Green }
        Write-Host "================================================================" -ForegroundColor Green

        # Dung TAI KHOAN chua? Hai tai khoan Tailscale la hai mang rieng: may giao vien dang nhap khac tai khoan voi may hoc sinh
        # thi khong bao gio thay nhau (day la loi hay gap nhat khi "cai xong ma khong ket noi duoc qua internet").
        $expectedFile = Join-Path $src "tailnet.txt"
        $expected = if (Test-Path $expectedFile) { (Get-Content $expectedFile -Raw).Trim() } else { "" }
        $okAccount = Show-TailscaleAccount $ts $expected
        $info = Get-TailscaleInfo $ts
        if ($info) {
            if ($info.Peers.Count -gt 0) { Write-Host "Thay $($info.Peers.Count) may khac trong mang Tailscale nay: $($info.Peers -join ', ')" -ForegroundColor Cyan }
            else { Write-Host "Chua thay may nao khac trong mang Tailscale nay (may hoc sinh chua cai, hoac dang nhap NHAM tai khoan)." -ForegroundColor Yellow }
        }
        if (-not $okAccount -and $expected) {
            $ans = (Read-Host "Dang xuat Tailscale va dang nhap lai bang DUNG tai khoan cua lop? (Enter = co, N = khong)").Trim()
            if ($ans -notmatch "^[nN]") {
                & $ts logout 2>$null | Out-Null
                Start-Sleep -Seconds 2
                Write-Host "Dang nhap Tailscale: hay chon DUNG tai khoan cua lop (mang '$expected')..." -ForegroundColor Cyan
                $ip = Connect-Tailscale $ts "" $tsName
                [void](Show-TailscaleAccount $ts $expected)
                Write-Host "IP Tailscale cua may giao vien: $ip   Ten may: $tsName" -ForegroundColor Green
            }
        }
    } catch {
        Write-Host "LOI Tailscale: $($_.Exception.Message)" -ForegroundColor Red
    }
}
Read-Host "Nhan Enter de dong"
