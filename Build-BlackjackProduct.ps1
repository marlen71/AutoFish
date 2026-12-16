param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or $PSVersionTable.PSVersion.Major -lt 5) {
    throw 'Build BlackJack Helper with Windows PowerShell 5.1.'
}
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
. (Join-Path $PSScriptRoot 'rmacro\tools\WindowsOcrReferences.ps1')
$csc = Join-Path ([System.Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw 'The .NET Framework C# compiler was not found.' }
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$output = Join-Path (Resolve-Path -LiteralPath $OutputDirectory).Path 'BlackjackProduct.dll'
$sources = @(
    'rmacro\client\BlackjackStrategy.cs', 'rmacro\client\BlackjackForm.cs',
    'rmacro\client\BlackjackCapture.cs', 'rmacro\client\BlackjackOcr.cs',
    'rmacro\client\BlackjackWindowsOcr.cs', 'rmacro\client\BlackjackOcrForm.cs',
    'rmacro\product\BlackjackProductEntry.cs'
) | ForEach-Object { Join-Path $PSScriptRoot $_ }
$references = @(
    [System.Diagnostics.Process].Assembly.Location, [System.Linq.Enumerable].Assembly.Location,
    [System.Drawing.Color].Assembly.Location, [System.Windows.Forms.Form].Assembly.Location
) + @(Get-BlackjackOcrReferences) | Select-Object -Unique
# Windows SDK metadata references System.Runtime 4.0; newer framework facades
# unify it at runtime. Suppress only this expected compatibility warning.
$arguments = @('/nologo', '/noconfig', '/target:library', '/platform:anycpu', '/optimize+', '/utf8output', '/warnaserror+', '/nowarn:1701', "/out:$output")
foreach ($reference in $references) { $arguments += "/reference:$reference" }
$arguments += $sources
$previousPreference = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$compilerOutput = & $csc @arguments 2>&1
$compilerExit = $LASTEXITCODE
$ErrorActionPreference = $previousPreference
foreach ($line in $compilerOutput) { Write-Host $line }
if ($compilerExit -ne 0) {
    $detail = (($compilerOutput | Out-String).Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A'))
    if ($detail.Length -gt 8000) { $detail = $detail.Substring(0, 8000) }
    Write-Output "::error title=BlackJack Helper compiler::$detail"
    throw "BlackJack Helper compilation failed with exit code $compilerExit."
}
Write-Host "Built $output"
