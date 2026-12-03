$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
function Invoke-DotNet { dotnet @args; if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed" } }

Invoke-DotNet test tests/DriveChat.Tests -c Release --nologo -v q
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
# Separate folders: the two programs differ only in case, DriveChat.exe and drivechat.exe.
foreach ($part in 'App', 'Cli') {
    Invoke-DotNet publish "src/DriveChat.$part" -c Release -r win-x64 --self-contained -o "dist/$part" --nologo -v q `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
}
Copy-Item install/* dist
Copy-Item skill, README.md dist -Recurse
