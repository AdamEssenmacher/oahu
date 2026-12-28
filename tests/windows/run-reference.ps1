# Run on a signed-in Windows 11 desktop. Pack both dependencies from this checkout.
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$project = Join-Path $repo 'samples/ReferenceApp/WinUI/ReferenceApp.WinUI.csproj'
$id = [Guid]::NewGuid().ToString('N')
$output = Join-Path $repo "artifacts/planner/$id"
$version = "0.0.0-winui.$id"
$feed = Join-Path $output 'feed'
New-Item -ItemType Directory -Path $feed | Out-Null
Write-Output "Planner results: $output"

# A unique version keeps the global NuGet cache from satisfying the sample with an earlier build.
@'
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="AdamE.Oahu*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
'@ | Set-Content "$output/NuGet.config" -Encoding utf8

function Test-Planner([string] $build) {
    $folder = Join-Path $output $build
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
            $expected = if ($phase -eq 'complete') { 'fresh 180 completed moved 120 saved' }
                        else { 'restart 120 editor reopen 180 detached favorite retry 135' }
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
    foreach ($library in 'core/AdamE.Oahu', 'windows/AdamE.Oahu.WinUI') {
        dotnet pack "src/$library" -c Release -o $feed "-p:Version=$version" -p:IsPackable=true -warnaserror
        if ($LASTEXITCODE) { throw "Packing $library failed." }
    }
    $settings = @("-p:OahuVersion=$version", "-p:RestoreConfigFile=$output/NuGet.config", '-warnaserror')
    dotnet build $project -c Debug -o "$output/Debug" -p:CheckPlanner=true @settings
    if ($LASTEXITCODE) { throw 'Planner Debug build failed.' }
    Test-Planner Debug
    dotnet publish $project -c Release -o "$output/NativeAOT" -p:CheckPlanner=true @settings
    if ($LASTEXITCODE) { throw 'Planner Native AOT publish failed.' }
    foreach ($file in 'App.xbf', 'PlannerWindow.xbf', 'TaskEditor.xbf', 'ReferenceApp.WinUI.pri') {
        if (!(Test-Path "$output/NativeAOT/$file")) { throw "Publish omitted $file." }
    }
    Test-Planner NativeAOT
    Write-Output 'PASS WinUI reference app in Debug and Native AOT'
} finally {
    Pop-Location
}
