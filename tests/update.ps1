# Installs an old build, updates it from the latest GitHub release and checks the result.
param([string]$Setup, [string]$Shots = 'shots')
. "$PSScriptRoot/ui.ps1"

$latest = (gh release view --json tagName --jq .tagName).TrimStart('v')
Start-Process $Setup
$p = Window ([IO.Path]::GetFileNameWithoutExtension($Setup)); Click $p 220 372; Start-Sleep 4; Stop-Process $p
Check 'old version installed' ((Get-Item $app).VersionInfo.FileVersion -eq '0.0.1.0')

Start-Process $app; $p = Window 'OpenInGoogleDocs'; Start-Sleep 3; Shot '8-update-offer'
Click $p 391 588; Start-Sleep 1; Shot '9-updating'; Start-Sleep 14; Shot '10-updated'
Check "updated to $latest" ((Get-Item $app).VersionInfo.FileVersion -eq "$latest.0")
Check 'the app is open again' ((Get-Process OpenInGoogleDocs).MainModule.FileName -eq $app)
Stop-Process -Name OpenInGoogleDocs
