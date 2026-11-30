#Requires -Version 7
<#
  Brings the editor's stickers: the emoji listed in tools\sticker-list.txt, from Noto Emoji (Google; its images are
  Apache-2.0, https://github.com/googlefonts/noto-emoji) at one pinned release. Downloads each listed picture and the set's
  LICENSE into a new empty temp folder, checks all of it against one pinned SHA-256, draws each picture whole in the middle
  of a transparent 160 px square into src\Kairos\Assets\Stickers\<name>.png, writes names.json there (name, group and the
  words in the nine languages) and licenses\NotoEmoji-Apache-2.0.txt, and deletes the temp folder.

  RUN ONLY AFTER THE OWNER'S YES TO THIS DOWNLOAD (the spec's section 8: "the fetch needs the owner's yes once"). Until
  then Kairos builds, tests and ships the same without the set: the Stickers pane offers From this PC alone.

  BEFORE THE FIRST RUN the three pinned values below are filled and checked: they were written from memory, with no way
  to look at the web, and none of them has been tried.
    $SetTag        a release tag that is there: https://github.com/googlefonts/noto-emoji/tags
    $SetPngFolder  the folder of that tag that holds emoji_u1f600.png 512 px wide
    $SetSha256     run this once with it empty: everything is downloaded into the temp folder, the value is printed and
                   NOTHING is written into the repository. Put the value here and run again: other bytes stop the run.
#>
$SetRepo = 'googlefonts/noto-emoji'
$SetTag = 'v2.047'          # checked 2026-11-22: the tag is there
$SetPngFolder = 'png/512'   # checked 2026-11-22: emoji_u1f600.png is there under this tag
$SetSha256 = 'c87bda4d180bf3034a838f0c3173929f9b4d6758d0eb331148ab8f1f80802862' # from the first run, 2026-11-22

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = Split-Path $PSScriptRoot
$out = Join-Path $repo 'src\Kairos\Assets\Stickers'
$languages = 'en', 'ar', 'de', 'es', 'fr', 'pt-BR', 'ru', 'zh-Hans', 'it'
$groups = 'faces', 'hands', 'nature', 'food', 'things', 'symbols'
$side = 160

# The list: code|name|group|words in the nine languages. A name becomes a file's name and a code part of a URL: both are checked.
$rows = foreach ($line in [IO.File]::ReadAllLines((Join-Path $PSScriptRoot 'sticker-list.txt'), [Text.Encoding]::UTF8)) {
    if (-not $line -or $line.StartsWith('#')) { continue }
    $f = $line.Split('|')
    if ($f.Count -ne 12) { throw "sticker-list.txt: not code|name|group and nine languages: $line" }
    if ($f[0] -cnotmatch '^[0-9a-f]{4,5}$') { throw "sticker-list.txt: not one code point in small hex: $line" }
    if ($f[1] -cnotmatch '^[a-z0-9-]+$') { throw "sticker-list.txt: not a sticker's name: $line" }
    if ($f[2] -cnotin $groups) { throw "sticker-list.txt: not one of the six groups: $line" }
    if ($f[3..11] | Where-Object { -not $_.Split(',')[0].Trim() }) { throw "sticker-list.txt: a language without a name: $line" }
    [pscustomobject]@{ Code = $f[0]; Name = $f[1]; Group = $f[2]; Words = $f[3..11] }
}
if (@($rows.Name | Sort-Object -Unique).Count -ne $rows.Count -or @($rows.Code | Sort-Object -Unique).Count -ne $rows.Count) {
    throw 'sticker-list.txt lists a name or a code twice'
}

$work = Join-Path ([IO.Path]::GetTempPath()) "kairos-stickers-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null
try {
    $base = "https://raw.githubusercontent.com/$SetRepo/$SetTag"
    Invoke-WebRequest "$base/LICENSE" -OutFile (Join-Path $work 'LICENSE')
    foreach ($row in $rows) {
        Invoke-WebRequest "$base/$SetPngFolder/emoji_u$($row.Code).png" -OutFile (Join-Path $work "$($row.Code).png")
    }

    # One value for all that came: each file's own SHA-256 in the list's order, then the SHA-256 of those lines.
    $sums = @('LICENSE') + @($rows | ForEach-Object { "$($_.Code).png" }) |
        ForEach-Object { "$_ $((Get-FileHash -LiteralPath (Join-Path $work $_) -Algorithm SHA256).Hash.ToLowerInvariant())" }
    $sha = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($sums -join "`n"))).ToLowerInvariant()
    if (-not $SetSha256) {
        Write-Output "Downloaded $($rows.Count) pictures of Noto Emoji $SetTag and its LICENSE. Nothing was written into the repository."
        Write-Output "Pin this at the top of tools\fetch-stickers.ps1 and run it again:  `$SetSha256 = '$sha'"
        return
    }
    if ($sha -cne $SetSha256) { throw "The download is not the pinned one: it is $sha, the script expects $SetSha256" }

    # Each picture whole, in the middle of a transparent square (the library's tiles and the editor take them as squares).
    Add-Type -AssemblyName System.Drawing
    New-Item -ItemType Directory $out -Force | Out-Null
    Get-ChildItem -LiteralPath $out -File | Where-Object Extension -in '.png', '.json' | Remove-Item # a sticker taken off the list goes
    foreach ($row in $rows) {
        $source = [Drawing.Image]::FromFile((Join-Path $work "$($row.Code).png"))
        $square = [Drawing.Bitmap]::new($side, $side, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [Drawing.Graphics]::FromImage($square)
        try {
            $g.InterpolationMode = 'HighQualityBicubic'
            $g.PixelOffsetMode = 'HighQuality'
            $g.CompositingQuality = 'HighQuality'
            $scale = $side / [Math]::Max($source.Width, $source.Height)
            $w = [int][Math]::Round($source.Width * $scale)
            $h = [int][Math]::Round($source.Height * $scale)
            $g.DrawImage($source, [Drawing.Rectangle]::new([int](($side - $w) / 2), [int](($side - $h) / 2), $w, $h))
            $square.Save((Join-Path $out "$($row.Name).png"), [Drawing.Imaging.ImageFormat]::Png)
        }
        finally {
            $g.Dispose()
            $square.Dispose()
            $source.Dispose()
        }
    }

    $names = foreach ($row in $rows) {
        $words = [ordered]@{}
        for ($i = 0; $i -lt $languages.Count; $i++) { $words[$languages[$i]] = $row.Words[$i] }
        [ordered]@{ name = $row.Name; group = $row.Group; words = $words }
    }
    $utf8 = [Text.UTF8Encoding]::new($false)
    [IO.File]::WriteAllText((Join-Path $out 'names.json'), ((ConvertTo-Json @($names) -Depth 4) -replace "`r?`n", "`r`n") + "`r`n", $utf8)
    $license = [IO.File]::ReadAllText((Join-Path $work 'LICENSE')) -replace "`r?`n", "`r`n"
    [IO.File]::WriteAllText((Join-Path $repo 'licenses\NotoEmoji-Apache-2.0.txt'), $license, $utf8)
    Write-Output "Wrote $($rows.Count) stickers of Noto Emoji $SetTag into $out, and licenses\NotoEmoji-Apache-2.0.txt"
    Write-Output 'Still to do by hand: a row for Noto Emoji in THIRD-PARTY-NOTICES.md, then build and run the StickerTests.'
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
