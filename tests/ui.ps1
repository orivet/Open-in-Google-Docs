# Helpers for driving the app's windows on real Windows. Dot-source after setting $Shots.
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
