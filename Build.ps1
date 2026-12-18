$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

# Widget (WinForms). Close the running widget first: Windows locks a running .exe.
$source = Join-Path $here 'CodexUsageWidget.cs'
$output = Join-Path $here 'CodexUsageWidget.exe'
Add-Type -Path @($source, (Join-Path $here 'Payroll.cs')) -OutputAssembly $output -OutputType WindowsApplication -ReferencedAssemblies @(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Security.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll'
)
Write-Host "Built: $output"

# Claude Code status-line bridge (console app run by Claude Code).
$bridgeSource = Join-Path $here 'ClaudeStatusBridge.cs'
$bridgeOutput = Join-Path $here 'ClaudeStatusBridge.exe'
Add-Type -Path $bridgeSource -OutputAssembly $bridgeOutput -OutputType ConsoleApplication -ReferencedAssemblies @(
    'System.dll',
    'System.Core.dll',
    'System.Web.Extensions.dll'
)
Write-Host "Built: $bridgeOutput"
Write-Host 'If the bridge is already installed, run Setup-ClaudeStatusLine.ps1 again to copy the new build.'
