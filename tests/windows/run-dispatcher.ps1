param(
    [ValidateSet('win-arm64','win-x64')]
    [string] $Runtime = $(if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' })
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/winui.ps1"
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$name = 'AdamE.Oahu.WinUI.DispatcherProbe'
$project = Join-Path $PSScriptRoot "$name/$name.csproj"
$output = Join-Path $repo "artifacts/dispatcher/$([Guid]::NewGuid().ToString('N'))"
Push-Location $repo
try {
    dotnet build $project -c Debug -r $Runtime --self-contained -o "$output/Debug" -warnaserror
    if ($LASTEXITCODE) { throw 'Dispatcher Debug build failed.' }
    Publish-WinUI $Runtime $project -c Release -o "$output/NativeAOT" -p:CheckDispatcherAot=true -warnaserror
    foreach ($build in 'Debug','NativeAOT') {
        $exe = "$output/$build/$name.exe"
        Assert-WinUIBinary $exe $Runtime
        $start = [Diagnostics.ProcessStartInfo]::new($exe)
        $start.WorkingDirectory = Join-Path $output $build
        $start.UseShellExecute = $false
        $start.RedirectStandardOutput = $true
        $probe = [Diagnostics.Process]::Start($start)
        try {
            if (!$probe.WaitForExit(45000)) {
                $probe.Kill()
                throw "$build dispatcher probe timed out."
            }
            $message = $probe.StandardOutput.ReadToEnd().Trim()
            if ($probe.ExitCode -ne 0 -or $message -notlike 'PASS WinUI initialization*') {
                throw "$build dispatcher probe failed ($($probe.ExitCode)). $message"
            }
            Write-Output "$Runtime $build $message"
        } finally {
            $probe.Dispose()
        }
    }
} finally {
    Pop-Location
}
