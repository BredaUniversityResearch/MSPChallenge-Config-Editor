<#
.SYNOPSIS  Runs the xUnit tests (tests/MspConfig.Core.Tests).
.PARAMETER Filter  Only run tests whose name contains this text, e.g. -Filter OverrideIndex
.PARAMETER ShowAll Show every test name and the full failure output.
#>
[CmdletBinding()]
param([string]$Filter, [switch]$ShowAll)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet SDK not found (install .NET 10 SDK)' }

$args2 = @('test', 'tests/MspConfig.Core.Tests', '--nologo')
if ($Filter) { $args2 += @('--filter', "FullyQualifiedName~$Filter") }
if ($ShowAll) { $args2 += @('--logger', 'console;verbosity=detailed') }
& dotnet @args2
exit $LASTEXITCODE
