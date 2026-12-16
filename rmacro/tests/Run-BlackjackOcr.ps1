$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
. (Join-Path $root 'rmacro\tools\WindowsOcrReferences.ps1')
$csc = Join-Path ([System.Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
$exe = Join-Path ([IO.Path]::GetTempPath()) ('blackjack-ocr-test-' + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    $sources = @(
        'rmacro\client\BlackjackStrategy.cs', 'rmacro\client\BlackjackForm.cs',
        'rmacro\client\BlackjackCapture.cs', 'rmacro\client\BlackjackOcr.cs',
        'rmacro\client\BlackjackWindowsOcr.cs', 'rmacro\client\BlackjackOcrForm.cs',
        'rmacro\tests\BlackjackOcrRunner.cs'
    ) | ForEach-Object { Join-Path $root $_ }
    $references = @(
        [System.Diagnostics.Process].Assembly.Location, [System.Linq.Enumerable].Assembly.Location,
        [System.Drawing.Color].Assembly.Location, [System.Windows.Forms.Form].Assembly.Location
    ) + @(Get-BlackjackOcrReferences) | Select-Object -Unique
    # The WinRT 4.0 facade reference is unified by newer .NET Framework versions.
    $argsForCsc = @('/nologo', '/noconfig', '/target:exe', '/utf8output', '/warnaserror+', '/nowarn:1701', "/out:$exe")
    foreach ($reference in $references) { $argsForCsc += "/reference:$reference" }
    $argsForCsc += $sources
    $ErrorActionPreference = 'Continue'
    $compilerOutput = & $csc @argsForCsc 2>&1
    $compilerExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    foreach ($line in $compilerOutput) { Write-Host $line }
    if ($compilerExit -ne 0) {
        $detail = ($compilerOutput | Out-String).Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
        if ($detail.Length -gt 5000) { $detail = $detail.Substring(0, 5000) }
        Write-Output "::error title=BlackJack OCR compiler::$detail"
        throw "BlackJack OCR compilation failed: $compilerExit"
    }
    $ErrorActionPreference = 'Continue'
    $fixtureDir = Join-Path $root 'rmacro\tests\fixtures\blackjack-ocr'
    $output = & $exe $fixtureDir 2>&1
    $testExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    foreach ($line in $output) { Write-Host $line }
    if ($testExit -ne 0) {
        $detail = ($output | Out-String).Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
        if ($detail.Length -gt 5000) { $detail = $detail.Substring(0, 5000) }
        Write-Output "::error title=BlackJack OCR tests::$detail"
        throw "BlackJack OCR tests failed: $testExit"
    }
    Write-Output "::notice title=BlackJack OCR tests::$output"
} finally { Remove-Item -LiteralPath $exe -Force -ErrorAction SilentlyContinue }
