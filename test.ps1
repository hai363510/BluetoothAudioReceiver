$ErrorActionPreference = 'Stop'
$testDir = Join-Path $PSScriptRoot ('test-data\' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $testDir | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /utf8output /codepage:65001 /target:exe "/out:$testDir\LoggingChecks.exe" /r:System.Runtime.Serialization.dll /r:System.Windows.Forms.dll "$PSScriptRoot\src\Settings.cs" "$PSScriptRoot\tests\LoggingChecks.cs"
if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed' }
$previousData = $env:BLUETOOTH_RECEIVER_DATA
try {
    $env:BLUETOOTH_RECEIVER_DATA = $testDir
    & "$testDir\LoggingChecks.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Logging checks failed' }
    & $compiler /nologo /utf8output /codepage:65001 /target:exe /platform:x64 "/out:$testDir\CastingChecks.exe" /r:System.Runtime.Serialization.dll /r:System.Windows.Forms.dll "$PSScriptRoot\src\Settings.cs" "$PSScriptRoot\src\Casting\OwnedProcess.cs" "$PSScriptRoot\src\Casting\ProcessArguments.cs" "$PSScriptRoot\src\Casting\AirPlayReceiver.cs" "$PSScriptRoot\tests\CastingChecks.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Casting check compilation failed' }
    & "$testDir\CastingChecks.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Casting checks failed' }
    & $compiler /nologo /utf8output /codepage:65001 /target:exe /platform:x64 "/out:$testDir\AudioChecks.exe" /r:System.Runtime.Serialization.dll /r:System.Windows.Forms.dll "$PSScriptRoot\src\Settings.cs" "$PSScriptRoot\src\AudioDiagnostics.cs" "$PSScriptRoot\tests\AudioChecks.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Audio check compilation failed' }
    & "$testDir\AudioChecks.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Audio diagnostics checks failed' }
} finally {
    $env:BLUETOOTH_RECEIVER_DATA = $previousData
}
