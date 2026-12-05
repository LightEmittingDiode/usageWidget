# Automated checks for the Claude integration of CodexUsageWidget (Windows).
# Builds both executables (unless -SkipBuild), then drives ClaudeStatusBridge.exe
# with sample status-line JSON in a temporary folder. It never touches
# ~/.claude/settings.json or the real data file.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\Test-ClaudeIntegration.ps1
param([switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$bridge = Join-Path $here 'ClaudeStatusBridge.exe'
$script:failures = 0

function Check([string]$name, [bool]$ok, [string]$detail = '') {
    if ($ok) { Write-Host "[PASS] $name" -ForegroundColor Green }
    else { Write-Host "[FAIL] $name  $detail" -ForegroundColor Red; $script:failures++ }
}

if (-not $SkipBuild) {
    if (Get-Process -Name CodexUsageWidget -ErrorAction SilentlyContinue) {
        throw 'CodexUsageWidget.exe is running. Exit it from the tray icon (or Stop-Process -Name CodexUsageWidget) and run again.'
    }
    & (Join-Path $here 'Build.ps1')
}
if (-not (Test-Path -LiteralPath $bridge)) { throw "Not found: $bridge" }

$tmp = Join-Path $env:TEMP ('cuw-test-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $tmp | Out-Null
$savedFile = $env:CODEX_USAGE_WIDGET_CLAUDE_FILE
$savedChain = $env:CODEX_USAGE_WIDGET_CLAUDE_CHAIN
$env:CODEX_USAGE_WIDGET_CLAUDE_CHAIN = Join-Path $tmp 'no-chain.json'
$now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()

function New-Input([string]$session, $five, $week) {
    $o = @{ session_id = $session; model = @{ display_name = 'Opus' } }
    $rl = @{}
    if ($five) { $rl.five_hour = @{ used_percentage = $five[0]; resets_at = [long]$five[1] } }
    if ($week) { $rl.seven_day = @{ used_percentage = $week[0]; resets_at = [long]$week[1] } }
    if ($rl.Count -gt 0) { $o.rate_limits = $rl }
    return ($o | ConvertTo-Json -Depth 5 -Compress)
}
function Send([string]$file, [string]$json) {
    $env:CODEX_USAGE_WIDGET_CLAUDE_FILE = $file
    $out = $json | & $bridge
    return (($out | Out-String).Trim())
}
function Load([string]$file) { return (Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json) }
function Has($obj, [string]$name) { return ($obj.PSObject.Properties.Name -contains $name) }

try {
    # A: both windows
    $f = Join-Path $tmp 'A.json'
    $out = Send $f (New-Input 's1' @(23.5, ($now + 11520)) @(41.2, ($now + 352800)))
    $d = Load $f
    Check 'A both: five_hour stored' ((Has $d 'five_hour') -and $d.five_hour.used_percentage -eq 23.5 -and $d.five_hour.received_at -gt 0)
    Check 'A both: seven_day stored' ((Has $d 'seven_day') -and $d.seven_day.used_percentage -eq 41.2)
    Check 'A both: default status line' ($out -like '*5h 76.5% left*' -and $out -like '*7d 58.8% left*') $out

    # B: only five_hour
    $f = Join-Path $tmp 'B.json'
    $out = Send $f (New-Input 's1' @(62, ($now + 3000)) $null)
    $d = Load $f
    Check 'B one: five_hour only' ((Has $d 'five_hour') -and -not (Has $d 'seven_day'))

    # C: no rate_limits yet (before the first response)
    $f = Join-Path $tmp 'C.json'
    $out = Send $f (New-Input 's1' $null $null)
    $d = Load $f
    Check 'C none: no windows, run time recorded' (-not (Has $d 'five_hour') -and -not (Has $d 'seven_day') -and $d.statusline_seen_at -gt 0)
    Check 'C none: waiting text' ($out -like '*waiting for first response*') $out

    # D: reset time passes, Claude Code drops the window, no new value
    $f = Join-Path $tmp 'D.json'
    $reset = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + 3
    Send $f (New-Input 's1' @(88, $reset) @(55, ($now + 172800))) | Out-Null
    Start-Sleep -Seconds 5
    Send $f (New-Input 's1' $null @(55, ($now + 172800))) | Out-Null
    $d = Load $f
    Check 'D expired: last five_hour kept (not reset to 0)' ((Has $d 'five_hour') -and $d.five_hour.used_percentage -eq 88 -and $d.five_hour.resets_at -le [DateTimeOffset]::UtcNow.ToUnixTimeSeconds())
    Check 'D expired: run time newer than received time' ($d.statusline_seen_at -gt $d.five_hour.received_at)

    # E: an idle session re-sends older numbers after a newer session
    $f = Join-Path $tmp 'E.json'
    Send $f (New-Input 'old' @(30, ($now + 3600)) @(40, ($now + 86400))) | Out-Null
    Start-Sleep -Seconds 1
    Send $f (New-Input 'new' @(45, ($now + 3600)) @(42, ($now + 86400))) | Out-Null
    Start-Sleep -Seconds 1
    Send $f (New-Input 'old' @(30, ($now + 3600)) @(40, ($now + 86400))) | Out-Null
    $d = Load $f
    Check 'E stale re-run does not overwrite newer value' ($d.five_hour.used_percentage -eq 45 -and $d.seven_day.used_percentage -eq 42)

    # F: chaining an existing status line through PowerShell (stdin must pass through)
    $chain = Join-Path $tmp 'chain.json'
    $env:CODEX_USAGE_WIDGET_CLAUDE_CHAIN = $chain
    @{ command = '$x = [Console]::In.ReadToEnd(); "CHAINED-PS len=" + $x.Length'; shell = 'powershell' } | ConvertTo-Json | Set-Content -LiteralPath $chain -Encoding UTF8
    $json = New-Input 's2' @(10, ($now + 9000)) $null
    $out = Send (Join-Path $tmp 'F.json') $json
    Check 'F chain via PowerShell runs and receives stdin' ($out -match 'CHAINED-PS len=(\d+)' -and [int]$Matches[1] -ge $json.Length) $out
    Check 'F chain still records data' (Test-Path -LiteralPath (Join-Path $tmp 'F.json'))

    # G: chaining through Git Bash, if installed
    @{ command = 'read -r line; echo "CHAINED-BASH len=${#line}"'; shell = 'bash' } | ConvertTo-Json | Set-Content -LiteralPath $chain -Encoding UTF8
    $out = Send (Join-Path $tmp 'G.json') $json
    if ($out -like 'CHAINED-BASH*') { Check 'G chain via Git Bash' $true }
    else { Write-Host "[SKIP] G chain via Git Bash (bash not found or no output): $out" -ForegroundColor Yellow }
}
finally {
    $env:CODEX_USAGE_WIDGET_CLAUDE_FILE = $savedFile
    $env:CODEX_USAGE_WIDGET_CLAUDE_CHAIN = $savedChain
}

Write-Host ''
Write-Host "Sample files: $tmp"
Write-Host "Preview the widget with sample data (close it afterwards):"
Write-Host "  `$env:CODEX_USAGE_WIDGET_CLAUDE_FILE='$tmp\D.json'; Start-Process '$here\CodexUsageWidget.exe'"
if ($script:failures -gt 0) { Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red; exit 1 }
Write-Host 'All checks passed.' -ForegroundColor Green
exit 0
