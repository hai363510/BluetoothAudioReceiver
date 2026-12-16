$ErrorActionPreference = 'Stop'
$packages = Join-Path $PSScriptRoot 'packages'
New-Item -ItemType Directory -Force $packages | Out-Null
$zip = Join-Path $packages 'contracts.zip'
Invoke-WebRequest -Uri 'https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.contracts/10.0.19041.1/microsoft.windows.sdk.contracts.10.0.19041.1.nupkg' -OutFile $zip -TimeoutSec 60
Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $packages 'contracts') -Force
Write-Host 'Restored Microsoft.Windows.SDK.Contracts 10.0.19041.1'
$frameworkZip = Join-Path $packages 'framework48.zip'
Invoke-WebRequest -Uri 'https://api.nuget.org/v3-flatcontainer/microsoft.netframework.referenceassemblies.net48/1.0.3/microsoft.netframework.referenceassemblies.net48.1.0.3.nupkg' -OutFile $frameworkZip -TimeoutSec 60
Expand-Archive -LiteralPath $frameworkZip -DestinationPath (Join-Path $packages 'framework48') -Force
Write-Host 'Restored Microsoft.NETFramework.ReferenceAssemblies.net48 1.0.3'
