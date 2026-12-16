param(
    [Parameter(Mandatory=$true)][string]$RuntimeRoot,
    [string]$Destination = (Join-Path $PSScriptRoot '../bin/runtime/uxplay')
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $RuntimeRoot).Path
foreach ($required in @('bin/uxplay.exe', 'bin/gst-inspect-1.0.exe', 'lib/gstreamer-1.0')) {
    if (!(Test-Path -LiteralPath (Join-Path $source $required))) { throw "Incomplete UxPlay/GStreamer runtime: $required" }
}
# Copy runtime files only; do not move or modify the source MSYS2 installation.
$target = [IO.Path]::GetFullPath($Destination)
if ($target.StartsWith($source + '\', [StringComparison]::OrdinalIgnoreCase) -or $target -eq $source) {
    throw 'Destination must be outside the source runtime.'
}
New-Item -ItemType Directory -Force (Join-Path $target 'bin') | Out-Null
foreach ($executable in @('uxplay.exe', 'gst-inspect-1.0.exe')) {
    Copy-Item -LiteralPath (Join-Path $source "bin/$executable") -Destination (Join-Path $target "bin/$executable") -Force
}
Get-ChildItem -LiteralPath (Join-Path $source 'bin') -Filter '*.dll' -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $target 'bin') -Force
}
foreach ($relative in @('lib/gstreamer-1.0', 'libexec/gstreamer-1.0', 'share/licenses')) {
    $from = Join-Path $source $relative
    if (Test-Path -LiteralPath $from) {
        $to = Join-Path $target $relative
        New-Item -ItemType Directory -Force $to | Out-Null
        Get-ChildItem -LiteralPath $from -Force | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $to -Recurse -Force }
    }
}
Write-Host "Imported runtime: $target"
Write-Host 'Keep upstream licenses and corresponding source with redistributed binaries; see docs/AIRPLAY.md.'
