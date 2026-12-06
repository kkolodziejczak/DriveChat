# -Version stamps the program; without it, it gets the version in Directory.Build.props.
param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
# Quote -p: arguments: PowerShell 7 reads an unquoted -p:Name=value given to a function as a parameter -p, and splits it.
function Invoke-DotNet { dotnet @args; if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed" } }

[string[]]$versionArgument = if ($Version) { "-p:Version=$Version" } else { @() }
Invoke-DotNet test tests/DriveChat.Tests -c Release --nologo -v q --filter 'Category!=Benchmark' @versionArgument # bench.ps1 runs the benchmark
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
# One DriveChat.exe, twice: with the .NET runtime inside, and a small one that needs the .NET 10 Desktop Runtime.
# dotnet compresses only a runtime the file carries.
foreach ($kind in @{ Folder = 'portable'; SelfContained = 'true' }, @{ Folder = 'requires-dotnet10'; SelfContained = 'false' }) {
    Invoke-DotNet publish src/DriveChat.App -c Release -r win-x64 -o "dist/$($kind.Folder)" --nologo -v q `
        "-p:SelfContained=$($kind.SelfContained)" "-p:EnableCompressionInSingleFile=$($kind.SelfContained)" `
        '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=none' @versionArgument
}

# Starts the built program the way an agent does, so a build whose MCP server doesn't answer never ships.
# -Log turns on DRIVECHAT_MCP_LOG, which must write the server's log to standard error; without it, nothing goes there.
function Test-McpServer([string]$Exe, [switch]$Log) {
    $smokeHome = Join-Path ([IO.Path]::GetTempPath()) "drivechat-smoke-$([guid]::NewGuid())"
    New-Item -ItemType Directory $smokeHome | Out-Null
    Set-Content (Join-Path $smokeHome 'settings.json') '{"Name":"Smoke","Chats":[]}'
    $start = [Diagnostics.ProcessStartInfo]::new((Resolve-Path $Exe).Path, 'mcp')
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $start.Environment['DRIVECHAT_HOME'] = $smokeHome
    $start.Environment['DRIVECHAT_MCP_LOG'] = if ($Log) { '1' } else { $null }
    $server = [Diagnostics.Process]::Start($start)
    $errors = $server.StandardError.ReadToEndAsync() # read from the start, so a full pipe never stops the server
    # Every wait is bounded: a program that hangs, for example on an error dialog, fails the build instead of stopping it.
    function Stop-Server([string]$Problem) {
        if (-not $server.HasExited) { $server.Kill(); $server.WaitForExit(5000) | Out-Null }
        $written = if ($errors.Wait(5000)) { $errors.Result.Trim() }
        throw "$Exe mcp $Problem$(if ($written) { " Standard error: $written" })"
    }
    try {
        $server.StandardInput.WriteLine('{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"build","version":"1"}}}')
        $server.StandardInput.Flush()
        $answer = $server.StandardOutput.ReadLineAsync()
        if (-not $answer.Wait(30000)) { Stop-Server 'did not answer within 30 s.' }
        $serverInfo = try { ($answer.Result | ConvertFrom-Json).result.serverInfo } catch { $null }
        if (-not $serverInfo) { Stop-Server "did not answer as an MCP server: $($answer.Result)" }
        $server.StandardInput.Close() # the agent leaves
        if (-not $server.WaitForExit(30000)) { Stop-Server 'did not stop when its input closed.' }
        if ($server.ExitCode -ne 0) { Stop-Server "exited with $($server.ExitCode)." }
        if (-not $errors.Wait(5000)) { Stop-Server 'kept standard error open after it stopped.' }
        $logged = [bool]$errors.Result.Trim()
        if ($Log -and -not $logged) { Stop-Server 'wrote no log with DRIVECHAT_MCP_LOG=1.' }
        if (-not $Log -and $logged) { Stop-Server 'wrote to standard error without DRIVECHAT_MCP_LOG.' }
    }
    finally {
        if (-not $server.HasExited) { $server.Kill() }
        Remove-Item $smokeHome -Recurse -Force -ErrorAction SilentlyContinue
    }
}
Test-McpServer dist/portable/DriveChat.exe
Test-McpServer dist/requires-dotnet10/DriveChat.exe -Log
