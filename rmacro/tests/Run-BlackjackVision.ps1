$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$csc = Join-Path ([System.Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
$exe = Join-Path ([IO.Path]::GetTempPath()) ('blackjack-vision-test-' + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    $sources = @(
        'rmacro\client\BlackjackStrategy.cs', 'rmacro\client\BlackjackForm.cs',
        'rmacro\client\BlackjackVision.cs', 'rmacro\client\BlackjackCapture.cs',
        'rmacro\client\BlackjackTrainingForm.cs', 'rmacro\client\BlackjackVisionForm.cs',
        'rmacro\tests\BlackjackVisionRunner.cs'
    ) | ForEach-Object { Join-Path $root $_ }
    $argsForCsc = @('/nologo', '/noconfig', '/target:exe', '/utf8output', '/warnaserror+', "/out:$exe",
        "/reference:$([System.Diagnostics.Process].Assembly.Location)",
        "/reference:$([System.Windows.Forms.Form].Assembly.Location)",
        "/reference:$([System.Drawing.Color].Assembly.Location)",
        "/reference:$([System.Linq.Enumerable].Assembly.Location)")
    foreach ($asset in @('rank_8.png', 'rank_10.png', 'rank_Q.png', 'button_hit.png', 'button_stand.png', 'button_double.png', 'button_split_disabled.png')) {
        $path = Join-Path $root ("rmacro\blackjack\assets\" + $asset)
        $argsForCsc += "/resource:$path,BlackjackVision.$asset"
    }
    $argsForCsc += $sources
    $ErrorActionPreference = 'Continue'
    $compilerOutput = & $csc @argsForCsc 2>&1
    $compilerExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    foreach ($line in $compilerOutput) { Write-Host $line }
    if ($compilerExit -ne 0) {
        $detail = ($compilerOutput | Out-String).Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
        if ($detail.Length -gt 5000) { $detail = $detail.Substring(0, 5000) }
        Write-Host "::error title=BlackJack vision compiler::$detail"
        throw "BlackJack vision compilation failed: $compilerExit"
    }
    $ErrorActionPreference = 'Continue'
    $output = & $exe $root 2>&1
    $testExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    foreach ($line in $output) { Write-Host $line }
    if ($testExit -ne 0) {
        $detail = ($output | Out-String).Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
        if ($detail.Length -gt 5000) { $detail = $detail.Substring(0, 5000) }
        Write-Output "::error title=BlackJack vision tests::$detail"
        throw "BlackJack vision tests failed: $testExit"
    }
    Write-Output "::notice title=BlackJack vision tests::$output"
} finally { Remove-Item -LiteralPath $exe -Force -ErrorAction SilentlyContinue }
