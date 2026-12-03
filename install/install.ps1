# Installs DriveChat for the current Windows user. Safe to run again, also as an update.
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$target = Join-Path $env:LOCALAPPDATA 'Programs\DriveChat'
$cli = Join-Path $target 'Cli'
$links = 'Desktop', 'Programs' | ForEach-Object { Join-Path ([Environment]::GetFolderPath($_)) 'DriveChat.lnk' }
$skills = '.claude', '.codex' | ForEach-Object { Join-Path $HOME $_ } | Where-Object { Test-Path $_ } | ForEach-Object { Join-Path $_ 'skills\drivechat' }

$running = Get-Process -Name DriveChat -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$target\", [StringComparison]::OrdinalIgnoreCase) }
if ($running) { throw 'DriveChat or an agent using it is running. Close it and try again.' }

function Set-UserPath([bool]$Present) {
    # Read without expanding, so entries such as %USERPROFILE% stay as they are.
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
    $old = [string]$key.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
    $entries = @($old -split ';' | Where-Object { $_ -and $_.TrimEnd('\') -ne $cli })
    if ($Present) { $entries += $cli }
    if (($entries -join ';') -ne $old) {
        $kind = if ($key.GetValueNames() -contains 'Path') { $key.GetValueKind('Path') } else { 'ExpandString' }
        $key.SetValue('Path', ($entries -join ';'), $kind)
        # Setting any variable this way tells Explorer to read the new PATH; the registry write alone does not.
        [Environment]::SetEnvironmentVariable('DRIVECHAT_INSTALL', $null, 'User')
    }
    $key.Dispose()
}

if (-not $Uninstall -and -not ((Test-Path -LiteralPath "$PSScriptRoot\App\DriveChat.exe") -and (Test-Path -LiteralPath "$PSScriptRoot\Cli\drivechat.exe") -and (Test-Path -LiteralPath "$PSScriptRoot\skill\drivechat\SKILL.md"))) {
    throw 'Unzip the whole DriveChat folder first.'
}
$new = "$target.new"
$old = "$target.old"
if ((Test-Path $old) -and -not (Test-Path $target)) { Move-Item $old $target } # an earlier update was cut off
$new, $old | Where-Object { Test-Path $_ } | ForEach-Object { Remove-Item $_ -Recurse -Force }
if ($Uninstall) {
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    $links + $skills | Where-Object { Test-Path $_ } | ForEach-Object { Remove-Item $_ -Recurse -Force }
    Set-UserPath $false
    "DriveChat is uninstalled. Your history and settings stay in $env:LOCALAPPDATA\DriveChat."
    return
}

# The installed version stays until the new one is copied completely.
New-Item -ItemType Directory -Force $new | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot\App", "$PSScriptRoot\Cli" $new -Recurse
if (Test-Path $target) { Move-Item $target $old }
try { Move-Item $new $target }
catch {
    if (Test-Path $old) { Move-Item $old $target }
    throw
}
if (Test-Path $old) { Remove-Item $old -Recurse -Force }
foreach ($link in $links) {
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
    $shortcut.TargetPath = Join-Path $target 'App\DriveChat.exe'
    $shortcut.Save()
}
Set-UserPath $true
foreach ($skill in $skills) {
    New-Item -ItemType Directory -Force $skill | Out-Null
    Copy-Item -LiteralPath "$PSScriptRoot\skill\drivechat\SKILL.md" $skill -Force
}
'DriveChat is installed. Open a new terminal to use the drivechat command.'
