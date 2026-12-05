# Connects Claude Code's status line to CodexUsageWidget.
#
#   .\Setup-ClaudeStatusLine.ps1              install (keeps an existing status line)
#   .\Setup-ClaudeStatusLine.ps1 -Status      show current state and the last received data
#   .\Setup-ClaudeStatusLine.ps1 -Uninstall   restore the previous status line
#
# Install copies ClaudeStatusBridge.exe to %USERPROFILE%\.claude\codex-usage-widget\
# and sets statusLine.command in %USERPROFILE%\.claude\settings.json (a backup is
# written next to it). An existing statusLine command is saved and still runs after
# the bridge, so its output stays the same.
param(
    [switch]$Uninstall,
    [switch]$Status,
    [ValidateSet('auto', 'bash', 'powershell', 'pwsh')]
    [string]$Shell = 'auto'
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$bridge = Join-Path $here 'ClaudeStatusBridge.exe'
if (-not (Test-Path -LiteralPath $bridge)) {
    throw 'ClaudeStatusBridge.exe를 찾을 수 없습니다. 먼저 Build.ps1을 실행하세요.'
}

if ($Uninstall) { & $bridge --uninstall }
elseif ($Status) { & $bridge --status }
else { & $bridge --install --shell $Shell }
exit $LASTEXITCODE
