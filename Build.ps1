$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

# Widget (WinForms). Close the running widget first: Windows locks a running .exe.
# Compiled with the same .NET Framework C# compiler Add-Type uses, through CodeDom so
# that app.ico can be embedded as the exe's icon.
$source = Join-Path $here 'CodexUsageWidget.cs'
$output = Join-Path $here 'CodexUsageWidget.exe'
$icon = Join-Path $here 'app.ico'
$cp = New-Object System.CodeDom.Compiler.CompilerParameters
$cp.GenerateExecutable = $true
$cp.OutputAssembly = $output
$cp.CompilerOptions = '/target:winexe /optimize+'
if (Test-Path $icon) { $cp.CompilerOptions += ' /win32icon:"' + $icon + '"' }
[void]$cp.ReferencedAssemblies.AddRange([string[]]@(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Security.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll'
))
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
$result = $provider.CompileAssemblyFromFile($cp, [string[]]@($source, (Join-Path $here 'Payroll.cs')))
$errors = @($result.Errors | Where-Object { -not $_.IsWarning })
if ($errors.Count -gt 0) {
    $errors | ForEach-Object { Write-Host $_.ToString() -ForegroundColor Red }
    throw 'Widget build failed.'
}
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
