$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$source = Join-Path $root 'dist\EternalCore-Server.exe'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ("Eternal owner's сервер " + [Guid]::NewGuid().ToString('N'))
$originalPath = $env:PATH; $originalHome = $env:PYTHONHOME; $originalPythonPath = $env:PYTHONPATH; $originalAppData = $env:LOCALAPPDATA
$launcher = $null; $window = $null
try {
    New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
    $exe = Join-Path $testRoot 'EternalCore-Server.exe'
    Copy-Item -LiteralPath $source -Destination $exe
    # The executable must not rely on a system Python, current checkout, PATH,
    # or externally installed Caddy. Keep the Windows system tools available.
    $env:PATH = "$env:WINDIR\System32;$env:WINDIR"
    $env:PYTHONHOME = 'Z:\not-installed-python'
    $env:PYTHONPATH = 'Z:\not-installed-python'
    $env:LOCALAPPDATA = Join-Path $testRoot 'local-appdata'
    $check = Start-Process -FilePath $exe -ArgumentList '--self-check' -WorkingDirectory $testRoot -PassThru
    if (-not $check.WaitForExit(120000)) { $check.Kill(); throw 'Packaged component self-check timed out.' }
    if ($check.ExitCode -ne 0) { throw "Packaged component self-check failed: $($check.ExitCode)" }

    $launcher = Start-Process -FilePath $exe -WorkingDirectory $testRoot -PassThru
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    do {
        Start-Sleep -Milliseconds 500
        $window = Get-Process -Name 'EternalCore-Server' -ErrorAction SilentlyContinue | Where-Object {
            $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle -like 'Eternal Core*Управление сервером'
        } | Select-Object -First 1
        $launcher.Refresh()
        if ($launcher.HasExited -and -not $window) { throw "Server manager exited before showing a window: $($launcher.ExitCode)" }
    } while (-not $window -and [DateTime]::UtcNow -lt $deadline)
    if (-not $window) { throw 'The packaged server-manager window did not appear.' }
    # Allow the background dependency check to complete before asking it to close.
    Start-Sleep -Seconds 10
    if ($env:SERVER_MANAGER_SCREENSHOT_DIR) {
        try {
            New-Item -ItemType Directory -Path $env:SERVER_MANAGER_SCREENSHOT_DIR -Force | Out-Null
            Add-Type -AssemblyName System.Drawing
            Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ManagerScreenNative {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
}
'@
            $rect = New-Object ManagerScreenNative+RECT
            if ([ManagerScreenNative]::GetWindowRect($window.MainWindowHandle, [ref]$rect)) {
                $width = $rect.Right - $rect.Left; $height = $rect.Bottom - $rect.Top
                if ($width -gt 0 -and $height -gt 0) {
                    $bitmap = New-Object Drawing.Bitmap $width, $height
                    $graphics = [Drawing.Graphics]::FromImage($bitmap)
                    try {
                        $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
                        $bitmap.Save((Join-Path $env:SERVER_MANAGER_SCREENSHOT_DIR 'server-manager.png'), [Drawing.Imaging.ImageFormat]::Png)
                    } finally { $graphics.Dispose(); $bitmap.Dispose() }
                }
            }
        } catch { Write-Warning "Could not capture optional screenshot: $($_.Exception.Message)" }
    }
    $null = $window.CloseMainWindow()
    if (-not $launcher.WaitForExit(20000)) { throw 'The packaged server-manager did not close cleanly.' }
    if ($launcher.ExitCode -ne 0) { throw "Packaged manager exit code: $($launcher.ExitCode)" }
    if (Test-Path -LiteralPath (Join-Path $testRoot 'data\rmacro.db')) { throw 'Merely opening the GUI unexpectedly created a database.' }
    Write-Output '::notice title=Portable Server Manager EXE::PASS: standalone EXE verified embedded components and opened/closed from an isolated Unicode path with no system Python on PATH. No existing data touched.'
}
finally {
    $env:PATH = $originalPath; $env:PYTHONHOME = $originalHome; $env:PYTHONPATH = $originalPythonPath; $env:LOCALAPPDATA = $originalAppData
    if ($window) { try { $window.Refresh(); if (-not $window.HasExited) { Stop-Process -Id $window.Id -Force } } catch {} }
    if ($launcher) { try { $launcher.Refresh(); if (-not $launcher.HasExited) { Stop-Process -Id $launcher.Id -Force } } catch {} }
    if (Test-Path -LiteralPath $testRoot) { Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue }
}
