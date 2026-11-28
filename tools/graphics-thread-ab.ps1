#Requires -Version 7
<#
L14: does libobs's time-critical graphics thread cost a game frame time? An A/B in alternating blocks while one game
plays: A = time-critical (as Kairos ships), B = the thread at its own normal priority. Only the engine's pipe is used:
no key presses, no window, no focus change.

Needs a Kairos built with the development tools (dev-graphics-critical / dev-graphics-normal answer only there: a local
release.ps1 -DevTools package, never published). Writes <Out>\blocks.csv (block, arm, start and end UTC, Kairos's
lagged and skipped shares in the block) and prints each arm's shares. The game's frame times come from PbzProbe when
-Probe is given (it follows Phantom Blade Zero until it learns --game); its frames are split by blocks.csv's times.

Pre-registered rule: adopt "normal graphics thread, raised while lagged frames show" only if, in BOTH pairs, the normal
arm has a 1 % low at least 3 % higher (or 20 % fewer spikes) AND Kairos's lagged share stays at or under 0.5 %;
otherwise keep time-critical. A null result on a 32-thread CPU proves nothing for 8-thread PCs.

  pwsh -File tools\graphics-thread-ab.ps1 -Out D:\ab\run1 [-BlockMinutes 2.5] [-Blocks 4] [-Probe <PbzProbe.exe>]
  pwsh -File tools\graphics-thread-ab.ps1 -SelfTest
#>
param(
    [string]$Out,
    [double]$BlockMinutes = 2.5,
    [int]$Blocks = 4,
    [string]$Probe,
    [string]$Pipe = $(if ($env:KAIROS_PIPE) { $env:KAIROS_PIPE } else { "Kairos.$((Get-Process -Id $PID).SessionId)" }),
    [switch]$SelfTest
)
$ErrorActionPreference = 'Stop'
(Get-Process -Id $PID).PriorityClass = 'BelowNormal'

# A part's share of its whole between two readings; null when the whole did not move or went back (a rebuild).
function Share([double]$partBefore, [double]$partAfter, [double]$wholeBefore, [double]$wholeAfter) {
    if ($wholeAfter -le $wholeBefore -or $partAfter -lt $partBefore) { return $null }
    return ($partAfter - $partBefore) / ($wholeAfter - $wholeBefore)
}

if ($SelfTest) {
    if ((Share 10 16 1000 1600) -ne 0.01) { throw 'share: 6 of 600' }
    if ($null -ne (Share 10 16 1000 1000)) { throw 'share: nothing rendered' }
    if ($null -ne (Share 10 2 1000 50)) { throw 'share: counters went back' }
    'self-test passed'
    exit 0
}
if (-not $Out) { throw '-Out is needed' }

function Send([string]$command) {
    $client = [IO.Pipes.NamedPipeClientStream]::new('.', $Pipe, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::CurrentUserOnly)
    try {
        $client.Connect(3000)
        $writer = [IO.StreamWriter]::new($client, [Text.UTF8Encoding]::new($false), 1024, $true)
        $writer.AutoFlush = $true
        $reader = [IO.StreamReader]::new($client, [Text.Encoding]::UTF8, $false, 1024, $true)
        $writer.WriteLine($command)
        return $reader.ReadLine()
    }
    finally { $client.Dispose() }
}

function Frames {
    $engine = (Send 'status' | ConvertFrom-Json).engine
    if (-not $engine) { throw 'Kairos is not recording anything (no pipeline): start the replay first' }
    if ($engine.recording) { throw 'a recording runs: stop it first (a recording changes the load)' }
    return $engine
}

$null = Frames
if ((Send 'dev-graphics-critical') -match 'unknown command') { throw 'this Kairos has no dev-graphics commands: install the local -DevTools build' }
New-Item -ItemType Directory -Force $Out | Out-Null
$probing = $false
if ($Probe) {
    # It lowers itself to below normal and writes frames.bin into the folder; hidden, no RTSS line.
    Start-Process -FilePath $Probe -ArgumentList '--no-osd', '--out', $Out -WindowStyle Hidden
    $probing = $true
}
$rows = [Collections.Generic.List[object]]::new()
try {
    for ($block = 0; $block -lt $Blocks; $block++) {
        $arm = if ($block % 2 -eq 0) { 'critical' } else { 'normal' }
        $null = Send "dev-graphics-$arm"
        $before = Frames
        $start = [DateTime]::UtcNow
        Start-Sleep -Milliseconds ([int]($BlockMinutes * 60000))
        $after = Frames
        $row = [pscustomobject]@{
            block   = $block + 1
            arm     = $arm
            start   = $start.ToString('o')
            end     = [DateTime]::UtcNow.ToString('o')
            lagged  = Share $before.laggedFrames $after.laggedFrames $before.renderedFrames $after.renderedFrames
            skipped = Share $before.skippedFrames $after.skippedFrames $before.totalFrames $after.totalFrames
        }
        $rows.Add($row)
        $rows | Export-Csv -Path (Join-Path $Out 'blocks.csv') -NoTypeInformation -Encoding utf8
        "block $($row.block) ($arm): lagged $('{0:P2}' -f $row.lagged), skipped $('{0:P2}' -f $row.skipped)"
    }
}
finally {
    $null = Send 'dev-graphics-critical' # as Kairos ships, whatever happened
    if ($probing) { Start-Process -FilePath $Probe -ArgumentList '--stop' -WindowStyle Hidden -Wait }
}
foreach ($arm in 'critical', 'normal') {
    $of = $rows | Where-Object arm -eq $arm
    $lag = ($of.lagged | Where-Object { $null -ne $_ } | Measure-Object -Average).Average
    $skip = ($of.skipped | Where-Object { $null -ne $_ } | Measure-Object -Average).Average
    "$arm (blocks $($of.block -join ', ')): Kairos lagged $('{0:P2}' -f $lag), skipped $('{0:P2}' -f $skip)"
}
"blocks: $(Join-Path $Out 'blocks.csv')$(if ($probing) { "; frames: $Out (split them by the blocks' times)" })"
