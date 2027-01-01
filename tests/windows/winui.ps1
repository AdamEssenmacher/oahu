# The build machine and target can differ, for example when running x64 apps on Windows on Arm.
function Assert-WinUIBinary([string] $Path, [string] $Runtime) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadInt32()
        if ($reader.ReadUInt32() -ne 0x4550) { throw "Missing PE signature in $Path" }
        $machine = $reader.ReadUInt16()
        $expected = @{ 'win-arm64' = 0xaa64; 'win-x64' = 0x8664 }
        if ($machine -ne $expected[$Runtime]) { throw "Expected $Runtime in $Path, found machine $machine." }
        Write-Output "Verified $Runtime executable $Path"
    } finally {
        $reader.Dispose()
    }
}

function Build-TextInput([string] $output, [string] $Runtime) {
    # Keep the Text Services fixture out of the app project and its normal publish.
    Push-Location $output
    try {
        & "$PSScriptRoot/build-text-input.cmd" $Runtime
        if ($LASTEXITCODE) { throw "Text input fixture build failed ($LASTEXITCODE)." }
    } finally {
        Pop-Location
    }
    Assert-WinUIBinary "$output/OahuTestInput.dll" $Runtime
}

function New-WinUIFeed([string] $repo, [string] $output, [string] $version) {
    $feed = Join-Path $output 'feed'
    New-Item -ItemType Directory -Path $feed | Out-Null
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
    foreach ($library in 'core/AdamE.Oahu', 'windows/AdamE.Oahu.WinUI') {
        dotnet pack "$repo/src/$library" -c Release -o $feed "-p:Version=$version" -warnaserror
        if ($LASTEXITCODE) { throw "Packing $library failed." }
    }
}

function Publish-WinUI([string] $Runtime) {
    if ($Runtime -eq 'win-x64' -and $env:PROCESSOR_ARCHITECTURE -eq 'ARM64') {
        & "$PSScriptRoot/publish-x64.cmd" -r $Runtime @args
    } else {
        dotnet publish -r $Runtime @args
    }
    if ($LASTEXITCODE) { throw "Native AOT publish failed for $Runtime ($LASTEXITCODE)." }
}
