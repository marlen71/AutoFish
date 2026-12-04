param([string]$Python = 'python')
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$build = Join-Path $root 'dist\server-manager-build'
$bundle = Join-Path $build 'bundle'
$venv = Join-Path $build 'venv'
New-Item -ItemType Directory -Path $build, $bundle -Force | Out-Null

# A private build venv; end users never install Python, pip or PyInstaller.
& $Python -m venv $venv
if ($LASTEXITCODE -ne 0) { throw 'Could not create the server-manager build venv.' }
$builderPython = Join-Path $venv 'Scripts\python.exe'
& $builderPython -m pip install --disable-pip-version-check --require-hashes --only-binary=:all: -r (Join-Path $root 'rmacro\server\manager-build-requirements.txt')
if ($LASTEXITCODE -ne 0) { throw 'Could not install hash-locked build dependencies.' }

# Download official assets for embedding. Verify complete archives/EXE before
# PyInstaller or any server code can use them. No user state is packaged.
$assets = @(
    @{ Repo='caddyserver/caddy'; Tag='v2.11.9'; Name='caddy_2.11.9_windows_amd64.zip'; Sha='ad93112d335ee687100c4c9f11bced16ca590377976b7fe7883882b9e797e472' },
    @{ Repo='caddyserver/caddy'; Tag='v2.11.9'; Name='caddy_2.11.9_windows_arm64.zip'; Sha='bdf5fa34e7f3646ee04f59634d66cbcbfa39516f08108d8661ff3ceb3913a0c7' },
    @{ Repo='marlen71/AutoFish'; Tag='eternal-core-v1.4.0'; Name='EternalCore.exe'; Sha='6475626f65df20a3b0eb9814cd73a741a3de31886cd0e1ec16ef964c5decc10f' }
)
foreach ($asset in $assets) {
    $path = Join-Path $bundle $asset.Name
    if ((Test-Path -LiteralPath $path -PathType Leaf) -and (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ne $asset.Sha) {
        Remove-Item -LiteralPath $path -Force
    }
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        & gh release download $asset.Tag --repo $asset.Repo --pattern $asset.Name --dir $bundle
        if ($LASTEXITCODE -ne 0) { throw "Could not download official build asset: $($asset.Name)" }
    }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ne $asset.Sha) {
        throw "Official build asset failed SHA-256 verification: $($asset.Name)"
    }
}

$arguments = @(
    '-m', 'PyInstaller', '--noconfirm', '--clean', '--onefile', '--windowed',
    '--name', 'EternalCore-Server', '--icon', (Join-Path $root 'assets\eternal-core.ico'),
    '--version-file', (Join-Path $root 'rmacro\server\manager-version.txt'),
    '--paths', (Join-Path $root 'rmacro\server'),
    '--add-data', "$bundle;bundle",
    '--add-data', "$(Join-Path $root 'rmacro\server\static');static",
    '--add-data', "$(Join-Path $root 'rmacro\server\licenses');licenses",
    '--specpath', (Join-Path $build 'spec'), '--workpath', (Join-Path $build 'work'),
    '--distpath', (Join-Path $root 'dist'), (Join-Path $root 'rmacro\server\manager_gui.py')
)
New-Item -ItemType Directory -Path (Join-Path $build 'spec') -Force | Out-Null
& $builderPython @arguments
if ($LASTEXITCODE -ne 0) { throw 'Could not build the portable server manager.' }
$exe = Join-Path $root 'dist\EternalCore-Server.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Server-manager EXE was not created.' }
Write-Host "Built $exe"
