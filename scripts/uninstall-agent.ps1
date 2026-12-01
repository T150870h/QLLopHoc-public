# Gỡ agent LopHoc khỏi máy học sinh. Cần quyền Administrator.
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"")
    exit
}
Unregister-ScheduledTask -TaskName "LopHoc Updater" -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName "LopHoc Agent" -Confirm:$false -ErrorAction SilentlyContinue
Get-Process -Name "LopHoc.Agent" -ErrorAction SilentlyContinue | Stop-Process -Force
Get-NetFirewallRule -DisplayName "LopHoc Agent*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
Remove-ItemProperty -Path "HKLM:\Software\Microsoft\Windows\CurrentVersion\Policies\System" -Name DisableTaskMgr -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path $env:ProgramFiles "LopHoc\Agent") -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:ProgramData "LopHoc") -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Da go LopHoc Agent." -ForegroundColor Green
Start-Sleep -Seconds 3
