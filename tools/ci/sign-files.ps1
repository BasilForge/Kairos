#Requires -Version 7
<#
  Velopack's --signTemplate when the signing happens elsewhere (SignPath, in .github\workflows\release.yml). vpk pack runs
  twice on the same stage folder:
  -Mode collect: copies each file Velopack would sign to <Dir>\<sha256>-<name>, and leaves it unsigned (that pack is
    thrown away). The folder goes to SignPath, which gives it back signed under the same names.
  -Mode swap: puts the signed copy (<Dir>\<sha256>-<name>) in place of each file. A file with none stops the pack: the
    second pack differs from the first. Only *-Setup.exe is left as it is (it holds the package): it is signed after.
  -SelfTest: collect, fake "signed" copies, swap, on temp files.
  Velopack calls it with "{{file...}}": every file to sign as one more argument.
#>
param(
    [ValidateSet('collect', 'swap')][string]$Mode,
    [string]$Dir,
    [Parameter(ValueFromRemainingArguments)][string[]]$Files,
    [switch]$SelfTest
)
$ErrorActionPreference = 'Stop'

function Invoke-Files([string]$mode, [string]$dir, [string[]]$files) {
    New-Item -ItemType Directory -Force $dir | Out-Null
    foreach ($file in $files) {
        $name = Split-Path $file -Leaf
        if ($name -like '*-Setup.exe') { continue }
        $copy = Join-Path $dir ("{0}-{1}" -f (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant(), $name)
        if ($mode -eq 'collect') { Copy-Item $file $copy -Force }
        elseif (Test-Path $copy) { Copy-Item $copy $file -Force }
        else { throw "${file}: no signed copy in $dir (the second pack differs from the first)" }
    }
}

if (-not $SelfTest) {
    Invoke-Files $Mode $Dir $Files
    exit 0
}

$root = Join-Path ([IO.Path]::GetTempPath()) "kairos-sign-files-$PID"
try {
    $app = 'Kairos.exe', 'Kairos.dll', 'Kairos-win-Setup.exe' | ForEach-Object {
        $f = Join-Path $root "app\$_"
        New-Item -Force $f -Value "unsigned $_" | Out-Null
        $f
    }
    Invoke-Files collect "$root\to-sign" $app
    $collected = @(Get-ChildItem "$root\to-sign")
    if ($collected.Count -ne 2) { throw "collect: $($collected.Count) files, expected 2 (never the Setup)" }
    # SignPath's part: the same names back, each one now "signed" (one byte more).
    New-Item -ItemType Directory "$root\signed" | Out-Null
    foreach ($c in $collected) { Set-Content (Join-Path "$root\signed" $c.Name) ((Get-Content $c.FullName -Raw) + '!') -NoNewline }
    Set-Content $app[2] 'another package' -NoNewline
    Invoke-Files swap "$root\signed" $app
    foreach ($f in $app[0..1]) { if ((Get-Content $f -Raw) -ne "unsigned $(Split-Path $f -Leaf)!") { throw "swap: $f is not the signed copy" } }
    if ((Get-Content $app[2] -Raw) -ne 'another package') { throw 'swap: the Setup was changed' }
    # A file that differs from the first pack stops the swap.
    Set-Content $app[0] 'changed' -NoNewline
    $stopped = $false
    try { Invoke-Files swap "$root\signed" $app } catch { $stopped = $_.Exception.Message -like '*differs*' }
    if (-not $stopped) { throw 'swap: a file that changed between the packs went through' }
    'sign-files self-test passed'
}
finally { Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue }
