# -Version stamps the program; without it, it gets the version in Directory.Build.props.
param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
# Quote -p: arguments: PowerShell 7 reads an unquoted -p:Name=value given to a function as a parameter -p, and splits it.
function Invoke-DotNet { dotnet @args; if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed" } }

[string[]]$versionArgument = if ($Version) { "-p:Version=$Version" } else { @() }
Invoke-DotNet test tests/DriveChat.Tests -c Release --nologo -v q @versionArgument
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
# One DriveChat.exe, twice: with the .NET runtime inside, and a small one that needs the .NET 10 Desktop Runtime.
# dotnet compresses only a runtime the file carries.
foreach ($kind in @{ Folder = 'portable'; SelfContained = 'true' }, @{ Folder = 'requires-dotnet10'; SelfContained = 'false' }) {
    Invoke-DotNet publish src/DriveChat.App -c Release -r win-x64 -o "dist/$($kind.Folder)" --nologo -v q `
        "-p:SelfContained=$($kind.SelfContained)" "-p:EnableCompressionInSingleFile=$($kind.SelfContained)" `
        '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=none' @versionArgument
}
