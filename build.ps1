# -Version stamps both programs; without it they get the version in Directory.Build.props.
param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
# Quote -p: arguments: PowerShell 7 reads an unquoted -p:Name=value given to a function as a parameter -p, and splits it.
function Invoke-DotNet { dotnet @args; if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed" } }

[string[]]$versionArgument = if ($Version) { "-p:Version=$Version" } else { @() }
Invoke-DotNet test tests/DriveChat.Tests -c Release --nologo -v q @versionArgument
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
# The window at the top; the command in its own folder, because the two names differ only in case.
foreach ($part in @{ App = 'dist' }, @{ Cli = 'dist/Cli' }) {
    Invoke-DotNet publish "src/DriveChat.$($part.Keys)" -c Release -r win-x64 --self-contained -o "$($part.Values)" --nologo -v q `
        '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:EnableCompressionInSingleFile=true' '-p:DebugType=none' @versionArgument
}
Copy-Item README.md dist
