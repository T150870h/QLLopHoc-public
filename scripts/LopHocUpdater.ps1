# Tac vu cap nhat LopHoc Agent. Chay bang quyen SYSTEM moi phut (do bo cai tao). Chi dung ky tu ASCII trong file nay.
# Agent (quyen hoc sinh) dat ban moi vao ProgramData\LopHoc\Update; script nay kiem tra lai chu ky bang chinh LopHoc.Agent.exe,
# thay file, khoi dong lai agent, va QUAY VE BAN CU neu ban moi khong chay on (khong bao "healthy" trong 4 phut).
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles "LopHoc\Agent"),
    [string]$DataDir = (Join-Path $env:ProgramData "LopHoc"),
    [string]$ProcessName = "LopHoc.Agent",
    [string]$TaskName = "LopHoc Agent",
    [int]$RollbackAfterMinutes = 4,
    [switch]$NoRestart
)
$ErrorActionPreference = "Stop"
$exe     = Join-Path $InstallDir "LopHoc.Agent.exe"
$bak     = "$exe.bak"
$stage   = Join-Path $DataDir "Update"
$state   = Join-Path $DataDir "State"
$pending = Join-Path $InstallDir "pending-update.json"
$badFile = Join-Path $stage "bad.json"
$log     = Join-Path $DataDir "updater.log"

function Write-Log([string]$m) {
    try {
        if ((Test-Path $log) -and ((Get-Item $log).Length -gt 200KB)) { Remove-Item $log -Force }
        Add-Content -Path $log -Value ("{0} {1}" -f (Get-Date -Format s), $m)
    } catch { }
}
# Thay file exe: doi ten file cu sang ".old" roi chep file moi vao cho cu. Windows cho doi ten file dang chay hoac dang bi
# antivirus giu (ghi de thi bi loi "user-mapped section"). Thu lai vai lan neu file dang bi khoa tam thoi.
function Update-AgentExe([string]$source) {
    $aside = "$exe.old"
    for ($i = 1; $i -le 8; $i++) {
        try {
            Remove-Item $aside -Force -ErrorAction SilentlyContinue
            if (Test-Path $exe) { Move-Item $exe $aside -Force -ErrorAction Stop }
            Copy-Item $source $exe -Force -ErrorAction Stop
            Remove-Item $aside -Force -ErrorAction SilentlyContinue
            return
        } catch {
            if (-not (Test-Path $exe) -and (Test-Path $aside)) { Move-Item $aside $exe -Force -ErrorAction SilentlyContinue }
            Start-Sleep -Seconds 1
        }
    }
    throw "Khong thay duoc file sau nhieu lan thu."
}
function Stop-Agent { Get-Process -Name $ProcessName -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 800 }
function Start-Agent { if (-not $NoRestart) { Start-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue } }
function Get-BadNumbers { if (Test-Path $badFile) { try { return @((Get-Content $badFile -Raw | ConvertFrom-Json).Numbers) } catch { } } return @() }
function Add-BadNumber([long]$n) {
    $list = @(@(Get-BadNumbers) + $n | Select-Object -Unique)
    (@{ Numbers = @($list) } | ConvertTo-Json -Compress) | Set-Content -Path $badFile -Encoding ASCII
}

if (-not (Test-Path $exe)) { exit 0 }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
# Danh sach ban loi het han sau 24 gio (vi du hoc sinh dang xuat ngay sau khi cap nhat khong phai loi cua ban moi).
if ((Test-Path $badFile) -and (((Get-Date) - (Get-Item $badFile).LastWriteTime).TotalHours -gt 24)) { Remove-Item $badFile -Force }

# 1) Dang theo doi mot ban vua cap nhat: on thi xoa dau, khong on thi quay ve ban cu.
if (Test-Path $pending) {
    try { $p = Get-Content $pending -Raw | ConvertFrom-Json } catch { Remove-Item $pending -Force; exit 0 }
    $healthy = $null
    $hf = Join-Path $state "healthy.json"
    if (Test-Path $hf) { try { $healthy = Get-Content $hf -Raw | ConvertFrom-Json } catch { } }
    if ($healthy -and ([long]$healthy.Number -eq [long]$p.Number)) {
        Remove-Item $pending -Force
        Write-Log "Cap nhat len $($p.Number) on dinh."
        exit 0
    }
    $age = ((Get-Date) - [datetime]::Parse($p.AppliedAt, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)).TotalMinutes
    if ($age -gt $RollbackAfterMinutes) {
        Write-Log "Ban $($p.Number) khong bao healthy sau $([int]$age) phut -> quay ve ban cu."
        Stop-Agent
        if (Test-Path $bak) { Update-AgentExe $bak }
        Add-BadNumber ([long]$p.Number)
        Remove-Item $pending -Force
        Start-Agent
    }
    exit 0
}

# 2) Co ban moi vua duoc agent dat vao thu muc tam?
$new = Join-Path $stage "agent.new"
$man = Join-Path $stage "agent.json"
if (-not ((Test-Path $new) -and (Test-Path $man))) { exit 0 }

$resultFile = "$man.result.txt"
Remove-Item $resultFile -Force -ErrorAction SilentlyContinue
$argList = @("--verify-update", "`"$new`"", "`"$man`"")
if (Test-Path $badFile) { $argList += "`"$badFile`"" }
$v = Start-Process -FilePath $exe -ArgumentList $argList -Wait -PassThru -WindowStyle Hidden
if ($v.ExitCode -ne 0) {
    $why = if (Test-Path $resultFile) { (Get-Content $resultFile -Raw).Trim() } else { "ma thoat $($v.ExitCode)" }
    Write-Log "Bo qua ban cap nhat khong hop le: $why"
    Remove-Item $new, $man, $resultFile -Force -ErrorAction SilentlyContinue
    exit 0
}

try {
    $number = [long](Get-Content $man -Raw | ConvertFrom-Json).Number
    Write-Log "Ap dung ban $number."
    Stop-Agent
    Copy-Item $exe $bak -Force
    Update-AgentExe $new
    @{ Number = $number; AppliedAt = (Get-Date -Format o) } | ConvertTo-Json -Compress | Set-Content -Path $pending -Encoding ASCII
    Remove-Item $new, $man, $resultFile -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $state "healthy.json") -Force -ErrorAction SilentlyContinue
    Start-Agent
} catch {
    Write-Log "LOI khi thay file: $($_.Exception.Message) -> khoi phuc ban cu."
    if (Test-Path $bak) { try { Update-AgentExe $bak } catch { } }
    Remove-Item $pending -Force -ErrorAction SilentlyContinue
    Start-Agent
}
