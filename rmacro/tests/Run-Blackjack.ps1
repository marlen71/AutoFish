$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$csc = Join-Path ([System.Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
$exe = Join-Path ([IO.Path]::GetTempPath()) ('blackjack-test-' + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    $sources = @('rmacro\client\BlackjackStrategy.cs', 'rmacro\client\BlackjackForm.cs', 'rmacro\tests\BlackjackRunner.cs') | ForEach-Object { Join-Path $root $_ }
    $argsForCsc = @('/nologo', '/noconfig', '/target:exe', '/utf8output', '/warnaserror+', "/out:$exe", "/reference:$([System.Windows.Forms.Form].Assembly.Location)", "/reference:$([System.Drawing.Color].Assembly.Location)", "/reference:$([System.Linq.Enumerable].Assembly.Location)") + $sources
    & $csc @argsForCsc
    if ($LASTEXITCODE -ne 0) { throw "Blackjack compilation failed: $LASTEXITCODE" }
    & $exe
    if ($LASTEXITCODE -ne 0) { throw "Blackjack tests failed: $LASTEXITCODE" }
} finally { Remove-Item -LiteralPath $exe -Force -ErrorAction SilentlyContinue }
