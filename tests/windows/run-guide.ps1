# Build and exercise the exact first-screen sample outside the source tree.
param(
    [ValidateSet('win-arm64','win-x64')]
    [string] $Runtime = $(if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }),
    [switch] $BuildOnly
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/winui.ps1"
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$id = [Guid]::NewGuid().ToString('N')
$output = Join-Path ([IO.Path]::GetTempPath()) "Oahu-$id"
if ($output.StartsWith("$repo\", [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Select a TEMP directory outside the checkout.'
}
$version = "0.0.0-winui.$id"
$sample = Join-Path $output 'FirstWinUI'
Write-Output "Guide results: $output"

function Test-HostPackage {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $package = "AdamE.Oahu.WinUI"
    $archive = [IO.Compression.ZipFile]::OpenRead("$output/feed/$package.$version.nupkg")
    try {
        $lib = "lib/net11.0-windows10.0.26100/$package"
        foreach ($file in 'README.md', "$lib.dll", "$lib.xml", "$lib.pri", "$package.nuspec") {
            if (!$archive.GetEntry($file)) { throw "Missing $file in host package." }
        }
        $reader = [IO.StreamReader]::new($archive.GetEntry('README.md').Open())
        try {
            if ($reader.ReadLine() -ne '# Oahu for WinUI 3') { throw 'Incorrect WinUI package README.' }
        } finally { $reader.Dispose() }
        $reader = [IO.StreamReader]::new($archive.GetEntry("$package.nuspec").Open())
        try { [xml] $manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $metadata = $manifest.package.metadata
        $core = @($metadata.dependencies.group.dependency | Where-Object id -eq 'AdamE.Oahu')
        if ($metadata.id -ne $package -or $metadata.version -ne $version -or $metadata.readme -ne 'README.md' -or
            $core.Count -ne 1 -or $core[0].version -ne $version -or $core[0].exclude -or
            ($core[0].include -and $core[0].include -ne 'All')) {
            throw "Check the host manifest and its transitive core assets."
        }
    } finally { $archive.Dispose() }
    $symbols = [IO.Compression.ZipFile]::OpenRead("$output/feed/$package.$version.snupkg")
    try {
        if (!$symbols.GetEntry("$lib.pdb")) { throw 'Missing host symbols.' }
    } finally { $symbols.Dispose() }
}

function Wait-Guide([scriptblock] $condition, [string] $step) {
    for ($attempt = 0; $attempt -lt 200; $attempt++) {
        if ($app.HasExited) { throw "App exited during $step ($($app.ExitCode))." }
        $app.Refresh()
        if (& $condition) { return }
        Start-Sleep -Milliseconds 100
    }
    throw "Timeout waiting for $step."
}

function Get-Control([string] $id) {
    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Test-Guide([string] $build) {
    $folder = Join-Path $output $build
    $exe = Join-Path $folder 'FirstWinUI.exe'
    Assert-WinUIBinary $exe $Runtime
    foreach ($file in 'App.xbf', 'MainWindow.xbf', 'FirstWinUI.pri') {
        if (!(Test-Path "$folder/$file")) { throw "$build omitted $file." }
    }
    if ($BuildOnly) { return }
    $engine = if ($build -eq 'Debug') { 'CoreCLR' } else { 'Native AOT' }
    $title = "Oahu Counter ($($Runtime.Substring(4)), $engine)"
    $app = Start-Process -FilePath $exe -WorkingDirectory $folder -PassThru
    try {
        Wait-Guide { $app.MainWindowTitle -eq $title } $title
        $window = [Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        Wait-Guide { (Get-Control Count).Current.Name -eq '41' } 'initial count'
        foreach ($action in 'Increment', 'Reset') {
            $button = Get-Control $action
            $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $value = if ($action -eq 'Increment') { '42' } else { '41' }
            Wait-Guide { (Get-Control Count).Current.Name -eq $value } "$action to $value"
        }
        if (!$app.CloseMainWindow() -or !$app.WaitForExit(10000) -or $app.ExitCode -ne 0) {
            throw "$title did not close cleanly."
        }
        Write-Output "PASS $Runtime $build $engine counter 41 -> 42 -> 41 and close"
    } finally {
        if (!$app.HasExited) { $app.Kill() }
        $app.Dispose()
    }
}

Push-Location $repo
try {
    New-WinUIFeed $repo $output $version
    Test-HostPackage
    New-Item -ItemType Directory -Path $sample | Out-Null
    Copy-Item samples/FirstWinUI/*.cs, samples/FirstWinUI/*.xaml, samples/FirstWinUI/*.csproj $sample
    Copy-Item global.json $output
    # Pin this feed's version in the copy so the sample can be rebuilt directly.
    $project = "$sample/FirstWinUI.csproj"
    (Get-Content $project -Raw).Replace('0.0.0-local', $version) | Set-Content $project -Encoding utf8
    Set-Location $sample
    if (!$BuildOnly) { Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes }
    dotnet build -c Debug -r $Runtime -o "$output/Debug" -warnaserror
    if ($LASTEXITCODE) { throw 'Guide Debug build failed.' }
    Test-Guide Debug
    Publish-WinUI $Runtime -c Release -o "$output/NativeAOT" -warnaserror
    Test-Guide NativeAOT
    if ($BuildOnly) { Write-Output "Built $Runtime guide in Debug and Native AOT. Window checks skipped." }
} finally {
    Pop-Location
}
