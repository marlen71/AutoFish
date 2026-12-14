# Build-time references only. Clients use the Windows Runtime already installed
# in Windows 10/11 and do not need the Windows SDK.
function Get-BlackjackOcrReferences {
    $runtime = [System.Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    $references = @((Join-Path $runtime 'System.Runtime.WindowsRuntime.dll'))
    $facadeCandidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.5.2\Facades\System.Runtime.dll'),
        (Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.5.1\Facades\System.Runtime.dll'),
        (Join-Path $runtime 'Facades\System.Runtime.dll'),
        (Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\Facades\System.Runtime.dll')
    )
    $facade = $facadeCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $facade) { throw 'The .NET Framework System.Runtime facade is required to build Windows OCR.' }
    $references += $facade
    $sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\UnionMetadata'
    # UnionMetadata also contains a Facade directory with type forwarders,
    # which is not the combined metadata needed for desktop OCR.
    $metadata = @(Get-ChildItem -Path (Join-Path $sdk '*\Windows.winmd') -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
        Sort-Object { [Version]$_.Directory.Name } -Descending)
    if ($metadata.Count -gt 0) { $references += $metadata[0].FullName }
    elseif (Test-Path -LiteralPath (Join-Path $sdk 'Windows.winmd')) { $references += (Join-Path $sdk 'Windows.winmd') }
    else {
        # Some developer machines have the system metadata but no Windows SDK.
        $systemMetadata = Join-Path $env:WINDIR 'System32\WinMetadata'
        foreach ($name in @('Windows.Foundation.winmd','Windows.Globalization.winmd','Windows.Graphics.winmd','Windows.Media.winmd','Windows.Storage.winmd')) {
            $path = Join-Path $systemMetadata $name
            if (-not (Test-Path -LiteralPath $path)) { throw 'Windows Runtime metadata not found; install the Windows 10/11 SDK to build the OCR module.' }
            $references += $path
        }
    }
    foreach ($path in $references) {
        if (-not (Test-Path -LiteralPath $path)) { throw "Windows OCR build reference not found: $path" }
    }
    return $references
}
