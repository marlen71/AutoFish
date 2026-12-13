$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$csc = Join-Path ([System.Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
$exe = Join-Path ([IO.Path]::GetTempPath()) ('blackjack-test-' + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    $sources = @('rmacro\client\BlackjackStrategy.cs', 'rmacro\client\BlackjackForm.cs', 'rmacro\tests\BlackjackRunner.cs') | ForEach-Object { Join-Path $root $_ }
    $argsForCsc = @('/nologo', '/noconfig', '/target:exe', '/utf8output', '/warnaserror+', "/out:$exe", "/reference:$([System.Diagnostics.Process].Assembly.Location)", "/reference:$([System.Windows.Forms.Form].Assembly.Location)", "/reference:$([System.Drawing.Color].Assembly.Location)", "/reference:$([System.Linq.Enumerable].Assembly.Location)") + $sources
    $ErrorActionPreference = 'Continue'
    $compilerOutput = & $csc @argsForCsc 2>&1
    $compilerExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    foreach ($line in $compilerOutput) { Write-Host $line }
    if ($compilerExit -ne 0) {
        $detail = ($compilerOutput | Out-String).Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
        Write-Host "::error title=Blackjack compiler::$detail"
        throw "Blackjack compilation failed: $compilerExit"
    }
    $ErrorActionPreference = 'Continue'
    $output = & $exe 2>&1
    $testExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    foreach ($line in $output) { Write-Host $line }
    if ($testExit -ne 0) {
        $detail = ($output | Out-String).Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
        if ($detail.Length -gt 3000) { $detail = $detail.Substring(0, 3000) }
        Write-Output "::error title=BlackJack Helper tests::$detail"
        throw "BlackJack Helper tests failed: $testExit"
    }
    Write-Output "::notice title=BlackJack Helper tests::$output"
} finally { Remove-Item -LiteralPath $exe -Force -ErrorAction SilentlyContinue }
