# Installs and uninstalls the app on real Windows: clicks through the windows, checks files and registry, takes screenshots.
param([string]$Setup, [string]$Shots = 'shots')
. "$PSScriptRoot/ui.ps1"

# --- install ---
Start-Process $Setup
$p = Window ([IO.Path]::GetFileNameWithoutExtension($Setup)); Shot '1-setup'
Click $p 220 372; Start-Sleep -Milliseconds 700; Shot '2-installing'; Start-Sleep 4; Shot '3-installed'
$desktop = [Environment]::GetFolderPath('Desktop'); $menu = [Environment]::GetFolderPath('Programs')
Check 'app copied' (Test-Path $app)
Check 'listed in Installed apps' ((Value 'Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenInGoogleDocs' 'UninstallString') -eq "`"$app`" --uninstall")
Check 'registered for Default apps' ((Value 'Software\RegisteredApplications' 'OpenInGoogleDocs') -eq 'Software\OpenInGoogleDocs\Capabilities')
Check '.xlsx command' ((Value 'Software\Classes\OpenInGoogleDocs.Sheet\shell\open\command' '') -eq "`"$app`" `"%1`"")
$shell = New-Object -ComObject WScript.Shell
foreach ($folder in $desktop, $menu) { Check "shortcut in $folder" ($shell.CreateShortcut("$folder\Open in Google Docs.lnk").TargetPath -eq $app) }
Stop-Process $p

# --- app window ---
Start-Process $app; $p = Window 'OpenInGoogleDocs'; Start-Sleep 3; Shot '4-main'
$before = $p.TotalProcessorTime; Start-Sleep 10; $p.Refresh()
$busy = ($p.TotalProcessorTime - $before).TotalMilliseconds
Check "an open window rests: $busy ms of CPU in 10 s" ($busy -lt 200)
Stop-Process $p; Start-Sleep 1

# --- opening files without a key gives a clear error; the second launch hands its file to the first ---
$files = 'a.xlsx', 'b.docx', 'c.pptx', 'd.xls', 'e.csv' | ForEach-Object { "$env:TEMP\$_" }; $files | ForEach-Object { Set-Content $_ 'x' }
$hasKey = Test-Path "$dir\client.json"
if (-not $hasKey) {
    $files | ForEach-Object { Start-Process $app "`"$_`"" }; Start-Sleep 7; Shot '5-upload-error'
    Check 'one upload window for five launches' (@(Get-Process OpenInGoogleDocs).Count -eq 1)
    Check 'every file was processed once' (@(Select-String -Path "$dir\errors.log" -Pattern 'UserError: The Google key is missing').Count -eq $files.Count)
    Stop-Process -Name OpenInGoogleDocs; Start-Sleep 1
}

# --- uninstall ---
Start-Process $app '--uninstall'; $p = Window 'OpenInGoogleDocs-uninstall'; Shot '6-uninstall'
Click $p 220 372; Start-Sleep 5; Shot '7-uninstalled'
Check 'folder removed' (-not (Test-Path $dir))
Check 'shortcuts removed' (-not (Test-Path "$desktop\Open in Google Docs.lnk") -and -not (Test-Path "$menu\Open in Google Docs.lnk"))
Check 'registry clean' (-not (Test-Path 'HKCU:\Software\OpenInGoogleDocs') -and -not (Test-Path 'HKCU:\Software\Classes\OpenInGoogleDocs.Sheet') -and
    -not (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenInGoogleDocs'))
Stop-Process $p
