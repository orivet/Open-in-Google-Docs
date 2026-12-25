# Installs and uninstalls the app on real Windows: clicks through the windows, checks files and registry, takes screenshots.
param([string]$Setup, [string]$Shots = 'shots')
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Shots | Out-Null
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class U {
  public struct R { public int L, T, Rt, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
[U]::SetProcessDPIAware() | Out-Null
$dir = "$env:LOCALAPPDATA\OpenInGoogleDocs"
$app = "$dir\OpenInGoogleDocs.exe"

function Shot($name) {
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object Drawing.Bitmap $b.Width, $b.Height
    [Drawing.Graphics]::FromImage($bmp).CopyFromScreen(0, 0, 0, 0, $bmp.Size)
    $bmp.Save("$((Resolve-Path $Shots).Path)\$name.png")
}
function Window($name) {
    for ($i = 0; $i -lt 50; $i++) {
        $p = Get-Process $name -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0 | Select-Object -First 1
        if ($p) { Start-Sleep 1; return $p }
        Start-Sleep -Milliseconds 200
    }
    Shot "no-window-$name"; throw "Window $name did not appear"
}
# Coordinates are relative to the window.
function Click($process, $x, $y) {
    $r = New-Object U+R; [U]::GetWindowRect($process.MainWindowHandle, [ref]$r) | Out-Null
    [U]::SetCursorPos($r.L + $x, $r.T + $y) | Out-Null; Start-Sleep -Milliseconds 300
    [U]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); [U]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
}
function Check($text, $ok) { if (-not $ok) { Shot 'failed'; throw "FAILED: $text" }; Write-Host "ok   $text" }
function Value($key, $name) { (Get-Item "HKCU:\$key" -ErrorAction SilentlyContinue)?.GetValue($name) }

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
Start-Process $app; $p = Window 'OpenInGoogleDocs'; Shot '4-main'; Stop-Process $p; Start-Sleep 1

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
