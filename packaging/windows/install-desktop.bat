@echo off
setlocal
set "MANGOTUI_SHORTCUT_DIR=%~dp0"
powershell.exe -NoProfile -NonInteractive -Command ^
  "$ErrorActionPreference = 'Stop';" ^
  "$directory = $env:MANGOTUI_SHORTCUT_DIR;" ^
  "$launcher = Join-Path $directory 'mongo-tui-desktop.exe';" ^
  "if (!(Test-Path -LiteralPath $launcher -PathType Leaf)) { throw ('Launcher not found: ' + $launcher) };" ^
  "$path = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'MangoTui.lnk';" ^
  "$shell = New-Object -ComObject WScript.Shell;" ^
  "$shortcut = $shell.CreateShortcut($path);" ^
  "$shortcut.TargetPath = $launcher;" ^
  "$shortcut.WorkingDirectory = $directory;" ^
  "$shortcut.IconLocation = $launcher + ',0';" ^
  "$shortcut.Save(); Write-Output $path"
exit /b %errorlevel%
