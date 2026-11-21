# Starts a separate, diagnostic copy of BrowsePocket (the Debug build) on its own data folder, so nothing from your
# normal BrowsePocket is touched or shared. It records, for every Netflix request, WHICH COOKIES were sent or refused
# and why (names and reasons only, never values) into diag-cookies.log in that folder.
#
# How to use: run this script, sign in to Netflix in the window that opens, press play on anything (the error is
# expected), then close that window. Then tell Claude it's done.
param(
    [string]$DataFolder = (Join-Path $env:LOCALAPPDATA 'BrowsePocket-Diagnostic')
)

$exe = Join-Path $PSScriptRoot '..\..\src\BrowsePocket.App\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\BrowsePocket.exe'
$exe = [System.IO.Path]::GetFullPath($exe)
if (-not (Test-Path $exe)) { throw "The Debug build isn't there yet: $exe" }

New-Item -ItemType Directory $DataFolder -Force | Out-Null
# The failing session had ad/tracker blocking and third-party-cookie blocking switched off for netflix.com; this copy
# starts the same way, so the log shows what happens in that situation.
$settings = Join-Path $DataFolder 'settings.json'
if (-not (Test-Path $settings)) { '{ "blocking": false, "block3pCookies": false }' | Set-Content $settings -Encoding utf8 }
$env:BP_DATA_DIR = $DataFolder
$env:BP_DIAG_COOKIES = '1'
Write-Host "Diagnostic BrowsePocket starting. Data folder: $DataFolder"
Write-Host "The log will be: $(Join-Path $DataFolder 'diag-cookies.log')"
Start-Process $exe -ArgumentList 'https://www.netflix.com/'
