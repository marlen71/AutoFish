param([string]$LegacySource = '', [string]$LegacyVersion = '1.3.0')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$directory = Join-Path ([IO.Path]::GetTempPath()) ('eternal-network-' + [Guid]::NewGuid().ToString('N'))
Add-Type -LiteralPath (Join-Path $PSScriptRoot 'UpdateNetworkRunner.cs')
if ($LegacySource) {
    # Run each published version in a separate process so assemblies with the
    # same simple name cannot be unified with the already loaded build.
    exit ([UpdateNetworkRunner]::Run($LegacySource, $directory, $LegacyVersion))
}
$source = Join-Path $root 'dist\EternalCore.exe'
$result = [UpdateNetworkRunner]::Run($source, $directory)
if ($result -ne 0) { exit $result }

$legacyDirectory = Join-Path ([IO.Path]::GetTempPath()) ('eternal-legacy-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $legacyDirectory | Out-Null
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $ProgressPreference = 'SilentlyContinue'
    $fixtures = @(
        @{ Version = '1.3.0'; Sha256 = '4a9598c0f967dde6cf22a4c5f993f24769feb0ef37a24db066fff084781db121' },
        @{ Version = '1.4.0'; Sha256 = '6475626f65df20a3b0eb9814cd73a741a3de31886cd0e1ec16ef964c5decc10f' }
    )
    foreach ($fixture in $fixtures) {
        $version = $fixture.Version
        $legacy = Join-Path $legacyDirectory "EternalCore-$version.exe"
        $url = "https://github.com/marlen71/AutoFish/releases/download/eternal-core-v$version/EternalCore.exe"
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $legacy
        if ((Get-FileHash -LiteralPath $legacy -Algorithm SHA256).Hash.ToLowerInvariant() -ne $fixture.Sha256) {
            throw "The published $version loader does not match its pinned SHA-256."
        }
        & (Join-Path $PSHOME 'powershell.exe') -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $PSCommandPath -LegacySource $legacy -LegacyVersion $version
        if ($LASTEXITCODE -ne 0) { throw "Legacy $version live update check failed: $LASTEXITCODE" }
    }
}
finally {
    if (Test-Path -LiteralPath $legacyDirectory) { Remove-Item -LiteralPath $legacyDirectory -Recurse -Force -ErrorAction SilentlyContinue }
}
