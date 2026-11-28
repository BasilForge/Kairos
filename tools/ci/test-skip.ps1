#Requires -Version 7
<#
  The test classes a build machine (GitHub Actions) cannot run, for KAIROS_TEST_SKIP: one line, names separated by spaces.
  The rule: a test file that uses FFmpeg's DLLs (TestFfmpeg), the graphics card (Direct3D 11), a WPF window or its STA
  thread (EditorUiTests.OnSta), Microsoft Edge WebView2, the clipboard or the engine (libobs) is left out, with every class
  it holds. New test classes follow the rule by themselves; a class the rule misses goes in $also, with its reason.
  The patterns name the use itself, not the word: a fake host's Clipboard property, a "WebView" folder name or a pipeline
  only constructed (it touches libobs once built) runs on the build machine too.
#>
$ErrorActionPreference = 'Stop'
$tests = Join-Path (Split-Path (Split-Path $PSScriptRoot)) 'tests\Kairos.Tests'
$needs = 'TestFfmpeg\.|D3D11|Vortice\.|ApartmentState\.STA|OnSta\(|new Window\b|\.Show\(\)|ShowDialog\(|Microsoft\.Web\.WebView2|CoreWebView2|PictureClipboard\.Copy\(|\bClipboard\.(Set|Get|Contains|Clear|Flush)|ObsHost\.Start\('
# CaptionRuntimeTests: four of them read the git-ignored releases\captions-runtime zip.
# PublishRunnerTests: PublishRunner.SelfTest hosts a hidden WebView2 (the test file names none of it).
$also = @('CaptionRuntimeTests', 'PublishRunnerTests')
$names = @(Get-ChildItem $tests -Filter *.cs | Where-Object { Select-String -Path $_.FullName -Pattern $needs -CaseSensitive -Quiet } |
    ForEach-Object { [regex]::Matches((Get-Content $_.FullName -Raw), '\bclass\s+(\w+Tests)\b') | ForEach-Object { $_.Groups[1].Value } }) + $also
if ($names.Count -lt 10) { throw "test-skip.ps1 found only $($names.Count) classes: has the rule stopped matching?" }
($names | Sort-Object -Unique) -join ' '
