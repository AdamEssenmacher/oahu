# Run on a signed-in, unlocked Windows desktop. Keep the test windows in the foreground.
param(
    [ValidateSet('win-arm64','win-x64')]
    [string] $Runtime,
    [switch] $RequireNative
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/winui.ps1"
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Architecture
$machine = switch ($cpu) {
    12 { 'win-arm64' }
    9  { 'win-x64' }
    default { throw "Unsupported processor architecture $cpu." }
}
if (!$Runtime) { $Runtime = $machine }
if ($Runtime -ne $machine -and ($RequireNative -or $Runtime -ne 'win-x64')) {
    throw "Cannot validate $Runtime natively on $machine."
}
$mode = if ($Runtime -eq $machine) { 'native' } else { 'emulated' }
$os = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
Write-Output "Windows $($os.EditionID) $($os.DisplayVersion) $($os.CurrentBuild).$($os.UBR) host=$machine target=$Runtime ($mode)"
Push-Location $repo
try {
    dotnet --info
    if ($LASTEXITCODE) { throw 'Could not identify the SDK.' }
    & "$PSScriptRoot/run-dispatcher.ps1" -Runtime $Runtime
    & "$PSScriptRoot/run-guide.ps1" -Runtime $Runtime
    & "$PSScriptRoot/run-conformance.ps1" -Runtime $Runtime
    & "$PSScriptRoot/run-reference.ps1" -Runtime $Runtime
    Write-Output "PASS WinUI host=$machine target=$Runtime ($mode) Debug and Native AOT"
} finally {
    Pop-Location
}
