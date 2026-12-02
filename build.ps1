# Biên dịch trên Windows (cần .NET 8 SDK). Kết quả ở dist\
#
# Ví dụ (điều khiển qua Tailscale):
#   .\build.ps1 -TeacherHost 100.101.102.103 -TailscaleAuthKey tskey-auth-xxxx
#
#   -TeacherHost       IP Tailscale (hoặc tên MagicDNS) của máy giáo viên; điền sẵn vào bộ cài học sinh.
#   -ClassKey          Mã lớp (>= 12 ký tự). Bỏ trống: tự sinh ngẫu nhiên và in ra màn hình.
#   -TailscaleAuthKey  Auth key của Tailscale để máy học sinh tự vào mạng, không cần đăng nhập từng máy.
#                      Nên dùng key "reusable" + "pre-approved" + tag riêng, hạn ngắn; xem README.
#   -Room              Tên phòng (ví dụ P1). Máy học sinh chỉ tự tìm máy giáo viên cùng tên phòng trong LAN.
#   -Label             Nhiều phòng máy: đặt tên bộ cài (ví dụ Phong1, Phong2). Mỗi lần build tạo thư mục
#                      dist\LopHoc-<ver>-<Label> và hai file nén dist\<Label>-GiaoVien.zip, dist\<Label>-HocSinh.zip,
#                      không xóa bộ cài của phòng khác. Mỗi phòng nên dùng MÃ LỚP RIÊNG (và máy giáo viên riêng).
#
#   -InternetProfile   Lớp điều khiển hoàn toàn qua internet (băng thông gửi của máy giáo viên là giới hạn): trình chiếu 2 khung/giây,
#                      rộng 1024 px, chất lượng 45; ảnh thu nhỏ 2 giây/lần.
#   -LowSpecTeacher    Máy giáo viên yếu (ví dụ 4 GB RAM, CPU cũ): trình chiếu 3 khung/giây, rộng 1280 px, chất lượng 55;
#                      máy học sinh gửi ảnh thu nhỏ 2 giây/lần để máy giáo viên đỡ giải mã / vẽ lại. Chỉnh được sau trong Cài đặt.
#
#   -BuildNumber      Số build = số phút kể từ 2026-01-01 (mặc định: bây giờ). Build nhiều phòng liên tiếp thì truyền CÙNG một số
#                      để máy học sinh các phòng cùng được coi là một bản.
#
# CẬP NHẬT TỰ ĐỘNG: mỗi lần build ký agent và giáo viên bằng khóa riêng keys\update-private.key (tự tạo lần đầu, KHÔNG đưa lên Git,
# HÃY SAO LƯU) và tạo dist\<Label>-CapNhat.zip: giải nén vào thư mục máy giáo viên (cạnh LopHoc.Teacher.exe) để thành thư mục
# update\. Chương trình giáo viên tự thay chính nó và hiện nút "Cập nhật máy học sinh".
#
# Ví dụ hai phòng:
#   .\build.ps1 -Label Phong1 -Room P1 -ClassKey <ma-1> -TeacherHost 100.x.x.x -TailscaleAuthKey tskey-auth-xxxx
#   .\build.ps1 -Label Phong2 -Room P2                      # mã lớp tự sinh; thêm -TeacherHost khi đã biết IP máy GV phòng 2
param(
    [string]$TeacherHost = "",
    [string]$ClassKey = "",
    [string]$TailscaleAuthKey = "",
    [string]$Room = "",
    [string]$Label = "",
    [switch]$LowSpecTeacher,
    [switch]$InternetProfile,
    [string]$BuildNumber = ""
    ,[string]$TailnetName = ""
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
if ($Room -notmatch '^[A-Za-z0-9 _\-]{0,32}$') { throw "Room chi gom chu cai/so/dau cach/gach, toi da 32 ky tu: $Room" }
if ($Label -notmatch '^[A-Za-z0-9_\-]{0,32}$') { throw "Label chi gom chu cai/so/gach, khong dau cach: $Label" }
$ver = "0.1.0"; $suffix = $(if ($Label) { "-$Label" } else { "" })
$out = "dist\LopHoc-$ver$suffix"
# Số build = số phút kể từ 2026-01-01 (tăng đều, nhỏ hơn 2^31 nên hợp lệ làm thành phần số phiên bản).
if (-not $BuildNumber) {
    $epoch = [datetime]::SpecifyKind([datetime]"2026-01-01", [DateTimeKind]::Utc)
    $BuildNumber = [string]([int]((Get-Date).ToUniversalTime() - $epoch).TotalMinutes + 1)
}
if ($BuildNumber -notmatch '^\d{1,9}$' -or [long]$BuildNumber -lt 1) { throw "BuildNumber phai la so nguyen duong < 10^9 (so phut ke tu 2026-01-01): $BuildNumber" }
$buildVer = "0.1.$BuildNumber"

if (-not $ClassKey) {
    $chars = [char[]](48..57 + 65..90 + 97..122)
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $sb = New-Object System.Text.StringBuilder
    $b = New-Object byte[] 1
    while ($sb.Length -lt 20) {
        $rng.GetBytes($b)
        if ($b[0] -lt 248) { [void]$sb.Append($chars[$b[0] % 62]) }   # 248 = 62*4: bỏ phần dư để không lệch xác suất
    }
    $ClassKey = $sb.ToString()
    Write-Host "Ma lop tu sinh: $ClassKey   (GHI LAI: may giao vien va hoc sinh phai dung cung ma)" -ForegroundColor Yellow
} elseif ($ClassKey.Length -lt 12) {
    throw "ClassKey phai co it nhat 12 ky tu khi dieu khien qua internet."
}
# TeacherHost: mot hoac nhieu dia chi (IP hoac ten may) ngan cach bang dau phay, vi du "192.168.1.103, 100.101.102.103".
if ($TeacherHost -and $TeacherHost -notmatch '^[A-Za-z0-9.\-]+([,; ]+[A-Za-z0-9.\-]+)*$') { throw "TeacherHost khong hop le: $TeacherHost" }
if (-not $TeacherHost) { Write-Warning "Chua co -TeacherHost: may hoc sinh se tu tim giao vien trong mang LAN (khong qua internet)." }

# Chỉ xóa bộ cài của chính lần build này, để các phòng khác trong dist\ còn nguyên.
Remove-Item publish, $out, "dist\LopHoc-$ver$suffix.zip" -Recurse -Force -ErrorAction SilentlyContinue
if ($Label) { Remove-Item "dist\$Label-GiaoVien.zip", "dist\$Label-HocSinh.zip" -Force -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Force "$out\GiaoVien", "$out\HocSinh", cache | Out-Null

# Khóa ký bản cập nhật: tạo lần đầu, các lần sau chỉ ghi lại khóa công khai (nhúng vào chương trình trước khi biên dịch).
dotnet run --project tools\UpdateTool -c Release -- keygen keys\update-private.key src\Common\UpdatePublicKey.cs
if ($LASTEXITCODE -ne 0) { throw "Khong tao duoc khoa ky cap nhat." }
dotnet test tests\CommonTests -v q
dotnet test tests\LoadTests -v q
foreach ($p in "StudentAgent", "TeacherConsole") {
  dotnet publish "src\$p\$p.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    -p:InformationalVersion=$buildVer -o "publish\$p"   # chỉ InformationalVersion: AssemblyVersion mỗi thành phần tối đa 65535
}

# Gói cập nhật có chữ ký: agent.exe + teacher.exe và manifest tương ứng.
New-Item -ItemType Directory -Force "$out\update" | Out-Null
Copy-Item publish\StudentAgent\LopHoc.Agent.exe "$out\update\agent.exe"
Copy-Item publish\TeacherConsole\LopHoc.Teacher.exe "$out\update\teacher.exe"
dotnet run --project tools\UpdateTool -c Release --no-build -- sign agent "$out\update\agent.exe" $buildVer keys\update-private.key "$out\update\agent.json"
if ($LASTEXITCODE -ne 0) { throw "Ky agent that bai." }
dotnet run --project tools\UpdateTool -c Release --no-build -- sign teacher "$out\update\teacher.exe" $buildVer keys\update-private.key "$out\update\teacher.json"
if ($LASTEXITCODE -ne 0) { throw "Ky teacher that bai." }

# Bộ cài Tailscale chính thức: tải một lần, để sẵn trong USB để máy học sinh khỏi phải tải lại.
$msi = "cache\tailscale-setup.msi"
if (-not (Test-Path $msi)) {
  Invoke-WebRequest "https://pkgs.tailscale.com/stable/tailscale-setup-latest-amd64.msi" -OutFile $msi -UseBasicParsing
}
$sig = Get-AuthenticodeSignature $msi
if ($sig.Status -ne "Valid" -or "$($sig.SignerCertificate.Subject)" -notmatch "Tailscale") { Remove-Item $msi; throw "File Tailscale tai ve khong co chu ky hop le." }

Copy-Item publish\TeacherConsole\LopHoc.Teacher.exe, scripts\install-teacher.ps1, scripts\CaiDat-GiaoVien.bat, scripts\tailscale-helper.ps1, $msi "$out\GiaoVien"
Copy-Item publish\StudentAgent\LopHoc.Agent.exe, scripts\install-agent.ps1, scripts\uninstall-agent.ps1, scripts\CaiDat-HocSinh.bat, scripts\GoCaiDat-HocSinh.bat, scripts\tailscale-helper.ps1, scripts\LopHocUpdater.ps1, scripts\chan-doan-hocsinh.ps1, scripts\ChanDoan-HocSinh.bat "$out\HocSinh"
# Bộ cài Tailscale (37 MB) chỉ cần cho máy học sinh khi có máy giáo viên ở xa (TeacherHost); chỉ chạy trong LAN thì không cần.
if ($TeacherHost) { Copy-Item $msi "$out\HocSinh" }

$agentCfg = [ordered]@{ ClassKey = $ClassKey; Room = $Room; TeacherHost = $TeacherHost }
$teacherCfg = [ordered]@{ ClassKey = $ClassKey; Room = $Room }
if ($LowSpecTeacher) {
    $teacherCfg.BroadcastFps = 3
    $teacherCfg.BroadcastWidth = 1280
    $teacherCfg.BroadcastJpegQuality = 55
    $agentCfg.ThumbnailIntervalMs = 2000
}
if ($InternetProfile) {
    # Lop dieu khien HOAN TOAN qua internet: gioi han la BANG THONG GUI cua may giao vien (vi du ~14 Mbps = ~1,7 MB/s cho 32 may).
    # Trinh chieu: 2 khung/giay, rong 1024, chat luong 45 (~30 KB/khung). Anh thu nho 2 giay/lan. May cham tu bo khung cu nen khong don hang.
    $teacherCfg.BroadcastFps = 2
    $teacherCfg.BroadcastWidth = 1024
    $teacherCfg.BroadcastJpegQuality = 45
    # Man hinh dung yen: gui lai khung sau 30 giay (mac dinh 10) - may vao lop sau da duoc gui khung gan nhat nen chi la luoi an toan.
    $teacherCfg.BroadcastRefreshSeconds = 30
    $agentCfg.ThumbnailIntervalMs = 2000
}
# Mang Tailscale cua lop (ten tai khoan / tailnet, vi du t150870h.github): ghi vao tailnet.txt de bo cai phat hien may DANG NHAP NHAM TAI KHOAN
# (hai tai khoan Tailscale la hai mang rieng, khong thay nhau). Tu doc tu Tailscale tren may build; hoac truyen -TailnetName.
if (-not $TailnetName) {
    foreach ($tsExe in "$env:ProgramFiles\Tailscale\tailscale.exe", "${env:ProgramFiles(x86)}\Tailscale\tailscale.exe") {
        if ((-not $TailnetName) -and (Test-Path $tsExe)) {
            try { $TailnetName = "$((((& $tsExe status --json 2>$null) | Out-String) | ConvertFrom-Json).CurrentTailnet.Name)" } catch { }
        }
    }
}
if ($TailnetName -and ($TeacherHost -or $TailscaleAuthKey)) {
    foreach ($role in "GiaoVien", "HocSinh") { Set-Content "$out\$role\tailnet.txt" $TailnetName -Encoding ASCII -NoNewline }
    Write-Host "Mang Tailscale cua lop: $TailnetName" -ForegroundColor Cyan
}
$agentCfg | ConvertTo-Json | Set-Content "$out\HocSinh\lophoc-agent.json" -Encoding UTF8
$teacherCfg | ConvertTo-Json | Set-Content "$out\GiaoVien\lophoc-teacher.json" -Encoding UTF8
if ($TailscaleAuthKey) { Set-Content "$out\HocSinh\tailscale-authkey.txt" $TailscaleAuthKey -Encoding ASCII -NoNewline }
Copy-Item README.md "$out\HUONG-DAN.md"
Compress-Archive -Path $out -DestinationPath "dist\LopHoc-$ver$suffix.zip" -Force
$updZip = "dist\$(if ($Label) { $Label } else { 'LopHoc' })-CapNhat.zip"
Compress-Archive -Path "$out\update" -DestinationPath $updZip -Force   # giải nén vào thư mục máy giáo viên -> update\
Write-Host "Xong: $updZip   (goi cap nhat tu dong, ban $buildVer)" -ForegroundColor Green
if ($Label) {
    Compress-Archive -Path "$out\GiaoVien\*" -DestinationPath "dist\$Label-GiaoVien.zip" -Force
    Compress-Archive -Path "$out\HocSinh\*" -DestinationPath "dist\$Label-HocSinh.zip" -Force
    Write-Host "Xong: dist\$Label-GiaoVien.zip  va  dist\$Label-HocSinh.zip   (phong: '$Room')" -ForegroundColor Green
}
Write-Host "Xong: dist\LopHoc-$ver$suffix.zip" -ForegroundColor Green
Write-Host "Thu muc HocSinh chua ma lop$(if ($TailscaleAuthKey) { ' va auth key Tailscale' }): chi de tren USB, khong dua len mang / Git." -ForegroundColor Yellow
