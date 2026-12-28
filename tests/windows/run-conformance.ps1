# Run in a signed-in Windows desktop session. Each invocation starts with fresh output and result paths.
param(
    [ValidateSet('win-arm64','win-x64')]
    [string] $Runtime = $(if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' })
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/winui.ps1"
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$name = 'AdamE.Oahu.WinUI.Conformance'
$project = Join-Path $PSScriptRoot "$name/$name.csproj"
$output = Join-Path $repo "artifacts/winui/$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $output | Out-Null
Write-Output "WinUI results: $output"

function Invoke-WindowCheck([string] $Build, [string] $Mode) {
    $folder = Join-Path $output $Build
    $expected = if ($Build -eq 'NativeAOT') { 'Native AOT' } else { 'Debug' }
    $result = Join-Path $output "$Build-$Mode.txt"
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $folder "$name.exe"
    $start.WorkingDirectory = $folder
    $start.Arguments = "--$Mode"
    $start.UseShellExecute = $false
    $start.EnvironmentVariables['OAHU_WINUI_RESULT'] = $result
    $process = [System.Diagnostics.Process]::Start($start)
    try {
        if (!$process.WaitForExit(45000)) {
            $process.Kill()
            throw "$Build --$Mode timed out after 45 seconds."
        }
        $code = $process.ExitCode
        if (!(Test-Path -LiteralPath $result -PathType Leaf)) {
            throw "$Build --$Mode exited with code $code without writing $result."
        }
        $message = [System.IO.File]::ReadAllText($result)
        Write-Output "$message (exit $code)"
        if ($Mode -eq 'fault') {
            if ($code -eq 0 -or $message -cne "FAULT $expected observer") {
                throw "$Build did not report the deliberate fault and terminate."
            }
        } elseif ($code -ne 0 -or $message -cne "PASS $expected replay click delivery edit list events replace unload reload cancel close children trace cleanup text selection composition recycle") {
            throw "$Build failed the conformance check."
        }
    } finally {
        $process.Dispose()
    }
}

Push-Location $repo
try {
    # Keep the Text Services fixture out of the app project and its normal publish.
    Push-Location $output
    try {
        & "$PSScriptRoot/build-text-input.cmd" $Runtime
        if ($LASTEXITCODE) { throw "Text input fixture build failed ($LASTEXITCODE)." }
    } finally {
        Pop-Location
    }

    dotnet build $project -r $Runtime -c Debug -o "$output/Debug" -warnaserror
    if ($LASTEXITCODE) { throw "Debug build failed ($LASTEXITCODE)." }
    Assert-WinUIBinary "$output/OahuTestInput.dll" $Runtime
    Assert-WinUIBinary "$output/Debug/$name.exe" $Runtime
    Copy-Item "$output/OahuTestInput.dll" "$output/Debug/"
    Invoke-WindowCheck Debug check
    Invoke-WindowCheck Debug fault

    Publish-WinUI $Runtime $project -c Release -o "$output/NativeAOT" -warnaserror
    foreach ($file in @('App.xbf', 'MainWindow.xbf', 'CounterView.xbf', 'LibraryWindow.xbf', 'BookView.xbf', 'EditingWindow.xbf', "$name.pri")) {
        if (!(Test-Path -LiteralPath "$output/NativeAOT/$file" -PathType Leaf)) {
            throw "Native AOT publish omitted $file."
        }
    }
    Assert-WinUIBinary "$output/NativeAOT/$name.exe" $Runtime
    Copy-Item "$output/OahuTestInput.dll" "$output/NativeAOT/"
    Invoke-WindowCheck NativeAOT check
    Invoke-WindowCheck NativeAOT fault
    Write-Output 'PASS WinUI conformance in Debug and Native AOT'
} finally {
    Pop-Location
}
