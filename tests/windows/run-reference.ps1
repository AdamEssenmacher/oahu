# Run on a signed-in Windows 11 desktop. Pack both dependencies from this checkout.
param(
    [ValidateSet('win-arm64','win-x64')]
    [string] $Runtime = $(if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' })
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/winui.ps1"
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$project = Join-Path $repo 'samples/ReferenceApp/WinUI/ReferenceApp.WinUI.csproj'
$id = [Guid]::NewGuid().ToString('N')
$output = Join-Path $repo "artifacts/planner/$id"
$version = "0.0.0-winui.$id"
Write-Output "Planner results: $output"

function Test-Planner([string] $build) {
    $folder = Join-Path $output $build
    Assert-WinUIBinary "$folder/ReferenceApp.WinUI.exe" $Runtime
    Copy-Item "$output/OahuTestInput.dll" $folder
    $name = if ($build -eq 'NativeAOT') { 'Native AOT' } else { 'Debug' }
    $fixture = [Guid]::NewGuid().ToString('N')
    $file = Join-Path $env:LOCALAPPDATA "Oahu/Planner/test-$fixture.json"
    if (Test-Path $file) { throw "Fixture already exists." }
    foreach ($phase in 'complete','restart') {
        $result = Join-Path $output "$build-$phase.txt"
        $start = New-Object System.Diagnostics.ProcessStartInfo
        $start.FileName = Join-Path $folder 'ReferenceApp.WinUI.exe'
        $start.WorkingDirectory = $folder
        $start.Arguments = "--$phase"
        $start.UseShellExecute = $false
        $start.EnvironmentVariables['OAHU_PLANNER'] = $fixture
        $start.EnvironmentVariables['OAHU_WINUI_RESULT'] = $result
        $process = [System.Diagnostics.Process]::Start($start)
        try {
            if (!$process.WaitForExit(45000)) {
                $process.Kill()
                throw "$build --$phase timed out."
            }
            $code = $process.ExitCode
            if (!(Test-Path $result)) { throw "$build --$phase exited with $code without a result." }
            $message = [IO.File]::ReadAllText($result)
            Write-Output "$message (exit $code)"
            $expected = if ($phase -eq 'complete') { 'fresh 180 completed moved 120 saved planner 9->1 joins 1' }
                        else { 'restart 120 editor reopen 180 detached filtered favorite composition retry 135 workspace 1 editor 7->1 edits 4->1' }
            if ($code -ne 0 -or $message -cne "PASS $name $expected") { throw "$build --$phase failed." }
            if (!(Test-Path $file)) { throw 'No planner on disk.' }
            Copy-Item $file "$output/$build-$phase.json"
        } finally {
            $process.Dispose()
        }
    }
    Remove-Item -LiteralPath $file
}

Push-Location $repo
try {
    New-WinUIFeed $repo $output $version
    Build-TextInput $output $Runtime
    $settings = @("-p:OahuVersion=$version", "-p:RestoreConfigFile=$output/NuGet.config", '-warnaserror')
    dotnet build $project -r $Runtime -c Debug -o "$output/Debug" -p:CheckPlanner=true @settings
    if ($LASTEXITCODE) { throw 'Planner Debug build failed.' }
    Test-Planner Debug
    Publish-WinUI $Runtime $project -c Release -o "$output/NativeAOT" -p:CheckPlanner=true @settings
    foreach ($file in 'App.xbf', 'PlannerWindow.xbf', 'TaskEditor.xbf', 'ReferenceApp.WinUI.pri') {
        if (!(Test-Path "$output/NativeAOT/$file")) { throw "Publish omitted $file." }
    }
    Test-Planner NativeAOT
    Write-Output 'PASS WinUI reference app in Debug and Native AOT'
} finally {
    Pop-Location
}
