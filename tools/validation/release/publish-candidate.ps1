#Requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('WindowsGui', 'WindowsCli', 'LinuxCli')]
    [string] $Target,

    [Parameter(Mandatory)]
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

function Get-SourceIdentity {
    $changes = git status --porcelain=v1 --untracked-files=normal --ignore-submodules=none
    if ($changes) {
        throw 'Candidate publishing requires a clean checkout, including initialized submodules.'
    }

    $commit = git rev-parse --verify HEAD
    $pins = [ordered]@{}
    foreach ($entry in (git submodule status --recursive)) {
        if ($entry -cnotmatch '^ (?<commit>[a-f0-9]{40}(?:[a-f0-9]{24})?) (?<path>.+?)(?: \(.+\))?$') {
            throw "Could not verify the pinned submodule checkout: $entry"
        }
        $pins.Add($Matches.path, $Matches.commit)
    }

    return [ordered]@{ commit = $commit; submodules = $pins }
}

function Get-SharedRendererShaderPack {
    param([Parameter(Mandatory)][string] $Application)

    $renderer = 'Slfx77.Multitool.WinUI.Direct3D12.dll'
    $namespace = 'Slfx77.Multitool.WinUI.Direct3D12.Scenes'
    $resource = "$namespace.shared-stock-scene.shaderpack"
    $compiler = 'shared/Multitool.Shared/tools/Slfx77.Multitool.ShaderPack/Slfx77.Multitool.ShaderPack.csproj'
    $reader = Join-Path $PSScriptRoot 'read_dotnet_assembly.py'
    $stage = [IO.Directory]::CreateTempSubdirectory('nmt-renderer-')
    $assembly = Join-Path $stage.FullName $renderer
    try {
        $null = python -B $reader $Application $renderer $assembly
        $verification = dotnet run --project $compiler --configuration Release --no-build --no-launch-profile -- check-embedded-consumer $assembly $resource $namespace StockSceneShaderPackManifest
        $result = [regex]::Match(($verification -join "`n").Trim(),
            '^' + [regex]::Escape($resource) + ': (?<bytes>[0-9]+) bytes, SHA-256 (?<sha>[0-9a-f]{64}), inventory (?<inventory>[0-9a-f]{64})\.$')
        if (!$result.Success) {
            throw 'The Shared shader verifier did not describe the published renderer pack.'
        }

        return [ordered]@{
            assembly = $renderer
            assemblyBytes = (Get-Item -LiteralPath $assembly).Length
            assemblySha256 = (Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash.ToLowerInvariant()
            resource = $resource
            bytes = [long]$result.Groups['bytes'].Value
            sha256 = $result.Groups['sha'].Value
            fingerprint = $result.Groups['inventory'].Value
        }
    }
    finally {
        if (Test-Path -LiteralPath $assembly) {
            Remove-Item -LiteralPath $assembly
        }
        $stage.Delete()
    }
}

$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $outputPath) {
    throw "Choose a new candidate output directory: $outputPath"
}

$framework = 'net10.0'
$runtime = 'win-x64'
$executable = 'NeversoftMultitool.exe'
$project = 'src/NeversoftMultitool/NeversoftMultitool.csproj'
# Restore and the later --no-restore publication must select the same intermediate assets directory.
$profile = '-p:AnalyzerProfile=Full'
$restoreArguments = @('restore', $project, '--locked-mode', '--configfile', 'NuGet.Config', '-p:Configuration=Release', $profile)
switch ($Target) {
    'WindowsGui' { $framework = 'net10.0-windows10.0.19041.0' }
    'LinuxCli' {
        $runtime = 'linux-x64'
        $executable = 'NeversoftMultitool'
        $restoreArguments += '-p:EnableWindowsTargeting=true'
    }
}
$publishArguments = @('publish', $project, '--no-restore', '-c', 'Release', '-f', $framework, '-r', $runtime, '--self-contained', $profile)

Push-Location -LiteralPath (Join-Path $PSScriptRoot '../../..')
try {
    $source = Get-SourceIdentity
    $sourceBefore = $source | ConvertTo-Json -Depth 5 -Compress
    $sdk = dotnet --version
    $expectedSdk = (Get-Content -LiteralPath global.json -Raw | ConvertFrom-Json).sdk.version
    if ($sdk -ne $expectedSdk) {
        throw "Expected the SDK pinned in global.json ($expectedSdk), got $sdk."
    }

    dotnet @restoreArguments
    dotnet @publishArguments -o $outputPath

    $sourceAfter = Get-SourceIdentity | ConvertTo-Json -Depth 5 -Compress
    if ($sourceBefore -cne $sourceAfter) {
        throw 'The source revision changed during candidate publishing.'
    }
    if ($env:GITHUB_SERVER_URL -and $env:GITHUB_REPOSITORY) {
        $source.repository = "$($env:GITHUB_SERVER_URL)/$($env:GITHUB_REPOSITORY)"
    }

    $projectDirectory = Split-Path -Parent $project
    foreach ($path in (git ls-files -- ":(glob)$projectDirectory/Core/**/*.NOTICE.md")) {
        $relative = [IO.Path]::GetRelativePath($projectDirectory, $path)
        $published = Join-Path $outputPath 'notices/NeversoftMultitool' $relative
        if (!(Test-Path -LiteralPath $published -PathType Leaf) -or
            (Get-Content -LiteralPath $path -Raw) -cne (Get-Content -LiteralPath $published -Raw)) {
            throw "The candidate must include the matching source-method notice: $relative"
        }
    }

    $binary = Get-Item -LiteralPath (Join-Path $outputPath $executable)
    $receipt = [ordered]@{
        schemaVersion = 1
        source = $source
        sdk = $sdk
        restoreArguments = $restoreArguments
        publishArguments = $publishArguments + @('-o', '.')
        binary = [ordered]@{
            path = $executable
            bytes = $binary.Length
            sha256 = (Get-FileHash -LiteralPath $binary.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
    $shaderPackPath = Join-Path $outputPath 'nmt-routes.shaderpack'
    if ($Target -eq 'WindowsGui') {
        $shaderPack = Get-Item -LiteralPath $shaderPackPath
        $receipt.shaderPack = [ordered]@{
            path = $shaderPack.Name
            bytes = $shaderPack.Length
            sha256 = (Get-FileHash -LiteralPath $shaderPack.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
        $receipt.sharedRendererShaderPack = Get-SharedRendererShaderPack -Application $binary.FullName
    }
    elseif (Test-Path -LiteralPath $shaderPackPath) {
        throw "The Windows GUI shader pack entered a CLI candidate: $shaderPackPath"
    }
    $receipt | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $outputPath 'BUILD-RECEIPT.json') -Encoding utf8
}
finally {
    Pop-Location
}
