param([string]$LoaderSource = '', [string]$CandidateSource = '')
$ErrorActionPreference = 'Stop'
if ($LoaderSource) {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    Add-Type -LiteralPath (Join-Path $PSScriptRoot 'BlackjackUpdateNetworkRunner.cs')
    # Keep live and candidate checks in separate processes: after publication
    # they can have the same assembly version but different build bytes.
    if ($CandidateSource) {
        $candidateProfile = Join-Path ([IO.Path]::GetTempPath()) ('blackjack-candidate-profile-' + [Guid]::NewGuid().ToString('N'))
        exit ([BlackjackUpdateNetworkRunner]::RunCandidate($LoaderSource, $candidateProfile, $CandidateSource))
    }
    $profile = Join-Path ([IO.Path]::GetTempPath()) ('blackjack-live-profile-' + [Guid]::NewGuid().ToString('N'))
    exit ([BlackjackUpdateNetworkRunner]::Run($LoaderSource, $profile))
}
$directory = Join-Path ([IO.Path]::GetTempPath()) ('blackjack-legacy-loader-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $directory | Out-Null
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $ProgressPreference = 'SilentlyContinue'
    $loader = Join-Path $directory 'EternalCore-1.5.0.exe'
    Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/marlen71/AutoFish/releases/download/eternal-core-v1.5.0/EternalCore.exe' -OutFile $loader
    $expected = '90c958a7d8bbccee3f4903202602edf5c2a04f1712bb749848cdefbd19541c40'
    if ((Get-FileHash -LiteralPath $loader -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected) {
        throw 'The published Eternal Core 1.5.0 loader does not match its pinned SHA-256.'
    }
    # A new process avoids assembly unification with the current build and
    # releases the published EXE file before the temporary directory is removed.
    $arguments = @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-LoaderSource', $loader)
    & (Join-Path $PSHOME 'powershell.exe') @arguments
    if ($LASTEXITCODE -ne 0) { throw "BlackJack live product update failed: $LASTEXITCODE" }
    if ($CandidateSource) {
        $candidateArguments = $arguments + @('-CandidateSource', (Resolve-Path -LiteralPath $CandidateSource).Path)
        & (Join-Path $PSHOME 'powershell.exe') @candidateArguments
        if ($LASTEXITCODE -ne 0) { throw "BlackJack candidate failed in the published loader: $LASTEXITCODE" }
    }
}
finally {
    if (Test-Path -LiteralPath $directory) { Remove-Item -LiteralPath $directory -Recurse -Force -ErrorAction SilentlyContinue }
}
