# Measures DriveChat with 1,000, 5,000 and 10,000 messages in a chat (tests/DriveChat.Tests/ChatTests.Bench.cs) and
# prints the times and sizes. Takes about a minute. The times are for this machine's disk, not a synced folder.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$env:DRIVECHAT_BENCH_OUT = Join-Path ([IO.Path]::GetTempPath()) "drivechat-bench-$([guid]::NewGuid()).txt"
try {
    dotnet test tests/DriveChat.Tests -c Release --nologo -v q --filter 'Category=Benchmark'
    if ($LASTEXITCODE -ne 0) { throw 'The benchmark failed.' }
    Get-Content $env:DRIVECHAT_BENCH_OUT
}
finally {
    Remove-Item $env:DRIVECHAT_BENCH_OUT -ErrorAction SilentlyContinue
    Remove-Item Env:DRIVECHAT_BENCH_OUT
}
