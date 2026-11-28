<#
  Puts the auto captions engine (CrispASR v0.8.55, its own Windows build with the Vulkan backend, unmodified) into
  third_party\crispasr\bin, where the release script zips it as the captions engine people download on first use. The
  download is checked against its pinned SHA-256. Only the five DLLs Kairos loads and the two notice files are kept
  (whisper.dll in the zip is crispasr.dll again). -Zip: a copy already on this PC, checked the same way.
  If CrispASR is ever updated, check CrispNative's exports and its open-parameters struct again (see that file).
#>
param(
    [string]$Zip,
    [string]$Work = (Join-Path $env:TEMP 'kairos-captions-engine')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$dest = Join-Path $repo 'third_party\crispasr\bin'
$tag = 'v0.8.55'
$name = 'crispasr-windows-x86_64-vulkan.zip'
$sha = '17c49ce37de0eedb8aa5077564fd29ec5f789c440057c3126cbe09bf7dd88c33'

New-Item -ItemType Directory -Force $Work | Out-Null
if (-not $Zip) {
    $Zip = Join-Path $Work $name
    if (-not (Test-Path $Zip)) { Invoke-WebRequest "https://github.com/CrispStrobe/CrispASR/releases/download/$tag/$name" -OutFile $Zip }
}
$got = (Get-FileHash $Zip -Algorithm SHA256).Hash
if ($got -ne $sha) { throw "${Zip}: SHA-256 $got, expected $sha" }

$unpacked = Join-Path $Work 'unpacked'
if (Test-Path $unpacked) { Remove-Item $unpacked -Recurse -Force }
Expand-Archive $Zip $unpacked
New-Item -ItemType Directory -Force $dest | Out-Null
foreach ($file in 'crispasr.dll', 'ggml.dll', 'ggml-base.dll', 'ggml-cpu.dll', 'ggml-vulkan.dll', 'LICENSE', 'THIRD_PARTY_NOTICES.txt') {
    Copy-Item (Get-ChildItem $unpacked -Recurse -File -Filter $file | Select-Object -First 1).FullName $dest -Force
}
Copy-Item (Join-Path $dest 'LICENSE') (Join-Path $repo 'licenses\CrispASR-MIT.txt') -Force
$mb = [math]::Round(((Get-ChildItem $dest -File | Measure-Object Length -Sum).Sum / 1MB), 1)
Write-Output "CrispASR $tag is in $dest ($mb MB)"
exit 0
