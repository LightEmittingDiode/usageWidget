$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $here 'CodexUsageWidget.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    throw 'CodexUsageWidget.exe를 찾을 수 없습니다.'
}

$startup = [Environment]::GetFolderPath('Startup')
$shortcutPath = Join-Path $startup 'Codex Usage Widget.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $here
$shortcut.Description = 'Codex 사용량 위젯'
$shortcut.Save()

Write-Host 'Windows 시작 프로그램에 등록했습니다.'
