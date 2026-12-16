param(
    [string]$Python = 'python',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../bin'),
    [Parameter(Mandatory=$true)][string]$VlcRoot
)
$ErrorActionPreference = 'Stop'
$base = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$component = Join-Path $base 'components/dlna'
$output = [IO.Path]::GetFullPath($OutputDirectory)
$vlc = (Resolve-Path -LiteralPath $VlcRoot).Path
foreach ($file in @('vlc.exe', 'libvlc.dll', 'libvlccore.dll', 'plugins')) {
    if (!(Test-Path -LiteralPath (Join-Path $vlc $file))) { throw "Incomplete VLC runtime: $file" }
}
$sslDirectory = & $Python -c 'import os, ssl; print(os.path.dirname(ssl.__file__))'
if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect Python TLS runtime' }
# Preserve auxiliary trust-policy files required by some Python distributions.
$tlsData = @(Get-ChildItem -LiteralPath $sslDirectory -Filter '*.pem' -File | ForEach-Object { '--add-data'; ($_.FullName + ';.') })
& $Python -m PyInstaller --noconfirm --clean --onedir --name DlnaWorker --collect-all aiohttp @tlsData `
    --distpath (Join-Path $output 'runtime/dlna') --workpath (Join-Path $component 'build') `
    --specpath (Join-Path $component 'build') (Join-Path $component 'worker.py')
if ($LASTEXITCODE -ne 0) { throw 'DLNA worker build failed' }
$target = Join-Path $output 'runtime/vlc'
if ([IO.Path]::GetFullPath($target).StartsWith($vlc + '\', [StringComparison]::OrdinalIgnoreCase) -or $target -eq $vlc) {
    throw 'VLC destination must be outside its source directory.'
}
New-Item -ItemType Directory -Force $target | Out-Null
Get-ChildItem -LiteralPath $vlc -Force | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $target -Recurse -Force }
Write-Host "DLNA worker and VLC ready: $output/runtime"
