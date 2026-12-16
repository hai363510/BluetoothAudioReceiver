param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin'))
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputDirectory)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $compiler /nologo /utf8output /codepage:65001 /target:exe /platform:x64 "/out:$output\DlnaLifecycleChecks.exe" `
    /r:System.Runtime.Serialization.dll /r:System.Windows.Forms.dll "$PSScriptRoot\src\Settings.cs" `
    "$PSScriptRoot\src\Casting\OwnedProcess.cs" "$PSScriptRoot\src\Casting\ProcessArguments.cs" `
    "$PSScriptRoot\src\Casting\DlnaReceiver.cs" "$PSScriptRoot\tests\DlnaLifecycleChecks.cs"
if ($LASTEXITCODE -ne 0) { throw 'DLNA lifecycle check compilation failed' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'app.config') -Destination (Join-Path $output 'DlnaLifecycleChecks.exe.config') -Force
$previous = $env:BLUETOOTH_RECEIVER_DATA
try {
    $env:BLUETOOTH_RECEIVER_DATA = Join-Path $PSScriptRoot ('test-data/dlna-' + [Guid]::NewGuid().ToString('N'))
    & "$output/DlnaLifecycleChecks.exe"
    if ($LASTEXITCODE -ne 0) { throw 'DLNA lifecycle checks failed' }
} finally {
    $env:BLUETOOTH_RECEIVER_DATA = $previous
    Remove-Item -LiteralPath (Join-Path $output 'DlnaLifecycleChecks.exe'), (Join-Path $output 'DlnaLifecycleChecks.exe.config') -Force -ErrorAction SilentlyContinue
}
