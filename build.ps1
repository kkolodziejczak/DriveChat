$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
function Invoke-DotNet { dotnet @args; if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed" } }

Invoke-DotNet test tests/DriveChat.Tests -c Release --nologo -v q
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
# The window at the top; the command in its own folder, because the two names differ only in case.
foreach ($part in @{ App = 'dist' }, @{ Cli = 'dist/Cli' }) {
    Invoke-DotNet publish "src/DriveChat.$($part.Keys)" -c Release -r win-x64 --self-contained -o "$($part.Values)" --nologo -v q `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
}
Copy-Item skill, README.md dist -Recurse
