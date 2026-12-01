# Microscopy Autofocus Pure Windows 10 UWP Launcher
$appId = "MicroscopyAutofocusUWP_7sc44jmh0wc8g!App"
Write-Host "Starting Microscopy Autofocus (Windows 10 UWP)..." -ForegroundColor Cyan
Start-Process "explorer.exe" "shell:AppsFolder\$appId"
Start-Sleep -Seconds 2
$proc = Get-Process MicroscopyAutofocusUWP -ErrorAction SilentlyContinue | Select-Object -Last 1
if ($proc) {
    Write-Host "Application is active! PID: $($proc.Id) | Memory: $([math]::Round($proc.WorkingSet64 / 1MB, 1)) MB" -ForegroundColor Green
} else {
    Write-Host "App started." -ForegroundColor Yellow
}
