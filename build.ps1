param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin'))
$ErrorActionPreference = 'Stop'
$base = $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.5.1'
if (!(Test-Path "$refs\Facades\System.Runtime.dll")) {
    $refs = Join-Path $base 'packages\framework48\build\.NETFramework\v4.8'
}
$winrt = Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime.WindowsRuntime') -Filter System.Runtime.WindowsRuntime.dll -Recurse | Select-Object -First 1
if (!(Test-Path "$framework\csc.exe") -or !$winrt -or !(Test-Path "$refs\Facades\System.Runtime.dll")) {
    throw 'Build requires the .NET Framework C# compiler and .NET Framework 4.5.1 reference assemblies.'
}
$out = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force $out | Out-Null
$arguments = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/warn:4', '/codepage:65001', '/utf8output', "/out:$out\BluetoothAudioReceiver.exe", "/win32manifest:$base\app.manifest", '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Runtime.Serialization.dll', "/r:$($winrt.FullName)", "/r:$refs\Facades\System.Runtime.dll", "/r:$refs\Facades\System.Threading.Tasks.dll", "/r:$refs\Facades\System.Runtime.InteropServices.WindowsRuntime.dll")
$contracts = Join-Path $base 'packages\contracts\ref'
if (!(Test-Path $contracts)) { throw 'Missing Microsoft.Windows.SDK.Contracts 10.0.19041.1; see README.md.' }
$arguments += @(Get-ChildItem $contracts -Recurse -Filter *.winmd | ForEach-Object { "/r:$($_.FullName)" })
$arguments += @(Get-ChildItem "$base\src" -Filter *.cs -Recurse | ForEach-Object FullName)
& "$framework\csc.exe" @arguments
if ($LASTEXITCODE -ne 0) { throw "Build failed: $LASTEXITCODE" }
Copy-Item "$base\app.config" "$out\BluetoothAudioReceiver.exe.config" -Force
Write-Host "Built: $out\BluetoothAudioReceiver.exe"
