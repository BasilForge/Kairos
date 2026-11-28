#Requires -Version 7
# Builds the game filters' DLLs (src\Kairos\Assets\GameFilters\KairosFilters64.dll and KairosFilters32.dll) from ReShade's
# source at a pinned tag with reshade-kairos.patch on top: no overlay, no update check (never online), Kairos's own file
# names (KairosFilters.ini, .log, .preset.ini), the preset read again when Kairos writes it, and no effects once Kairos
# is gone from the PC. Needs git, Python and Visual Studio's C++ build tools. -Source keeps the checkout between runs.
param([string]$Source = (Join-Path $env:TEMP 'kairos-reshade'))
$ErrorActionPreference = 'Stop'
$Tag = 'v6.8.0'
$Commit = '18deaa52de0c425a78b329e9cb3c497281cd00ec' # checked 2026-11-22
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$assets = Join-Path $repo 'src\Kairos\Assets\GameFilters'

if (-not (Test-Path (Join-Path $Source '.git'))) {
    git -c advice.detachedHead=false clone --depth 1 --branch $Tag --recurse-submodules --shallow-submodules -q https://github.com/crosire/reshade.git $Source
    if ($LASTEXITCODE -ne 0) { throw 'clone failed' }
}
Push-Location $Source
try {
    if ((git rev-parse HEAD) -ne $Commit) { throw "$Tag is not $Commit any more: check it before building" }
    git checkout -q -- . # start from the tag itself, then put the patch on
    git apply (Join-Path $PSScriptRoot 'reshade-kairos.patch')
    if ($LASTEXITCODE -ne 0) { throw 'the patch does not apply' }
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
    (Get-Process -Id $PID).PriorityClass = 'BelowNormal'
    foreach ($bits in '64', '32') {
        & $msbuild ReShade.sln /t:ReShade /p:Configuration=Release "/p:Platform=$bits-bit" /m /nr:false /v:minimal /nologo
        if ($LASTEXITCODE -ne 0) { throw "$bits-bit build failed" }
        $dll = Get-ChildItem bin -Recurse -Filter "ReShade$bits.dll" | Where-Object FullName -match 'Release\\' | Select-Object -First 1
        Copy-Item $dll.FullName (Join-Path $assets "KairosFilters$bits.dll") -Force
        "KairosFilters$bits.dll {0:N0} KB" -f ($dll.Length / 1KB)
    }
} finally { Pop-Location }
