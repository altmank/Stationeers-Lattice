#Requires -Version 7.5
# Static checks of vm-run.psd1 (the file the shared VM-run kit reads). Touches no game, VM or build.
# Run: pwsh -NoProfile -File vm-run.tests.ps1   Exit 0 when every check holds, 1 otherwise.
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { Write-Host 'SKIP vm-run.tests.ps1: needs Windows (it builds backslash paths the script reads)'; exit 0 }
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$file = "$PSScriptRoot\vm-run.psd1"
$raw = [IO.File]::ReadAllText($file)
$bad = 0
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { Write-Host "ok   $name" } else { $script:bad++; Write-Host "FAIL $name $detail" }
}

# True when the text names the mode as a quoted literal or as a StartsWith("<prefix>" the mode starts with.
function Test-ModeListed([string] $text, [string] $mode) {
    if ($text -match "`"$([regex]::Escape($mode))`"") { return $true }
    foreach ($m in [regex]::Matches($text, 'StartsWith\("([^"]+)"')) { if ($mode.StartsWith($m.Groups[1].Value, [StringComparison]::Ordinal)) { return $true } }
    return $false
}
# The run's mode when it has no saved world to wait for (WorldBuild or NoWorld), else $null.
function Get-WorldlessMode($run) {
    if (-not ($run.WorldBuild -or $run.NoWorld)) { return $null }
    $m = [regex]::Match([string] $run.GameArgs, '-lattice-live (\S+)')
    if ($m.Success) { $m.Groups[1].Value } else { $null }
}
# The text of LiveRun.cs's limit selection: the `_limit = ...;` statement.
function Get-LimitSelection([string] $liveRun) { [regex]::Match($liveRun, '_limit = [^;]*;').Value }

# The kit strips [ordered] before Import-PowerShellDataFile, which refuses it.
$tmp = Join-Path ([IO.Path]::GetTempPath()) "vm-run-$PID.psd1"
try {
    [IO.File]::WriteAllText($tmp, [regex]::Replace($raw, '\[ordered\]\s*(?=@\{)', ''))
    $c = Import-PowerShellDataFile -LiteralPath $tmp
} finally { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
Check 'the file loads' ([bool] $c)

$names = @('catalogue-export', 'render-timing', 'render', 'render-look', 'render-perf', 'bigbase-build', 'bigbase-load', 'builder-turns', 'support-parity')
Check 'exactly the nine runs' ((@($c.Runs.Keys | Sort-Object) -join ',') -eq (($names | Sort-Object) -join ','))
$tokens = 'data', 'out', 'savefile'   # vm-client-run's own tokens, passed through the kit untouched
foreach ($n in $names) {
    $r = $c.Runs[$n]
    Check "$n ExpectedMinutes > 0" ($r.ExpectedMinutes -gt 0)
    # catalogue-export runs no live mode (no -lattice-live): it has no mode name, no 'LIVE done' phase and no hooks (they need a live mode).
    if ($n -ne 'catalogue-export') {
        Check "$n GameArgs names its own mode" ($r.GameArgs -match "-lattice-live $([regex]::Escape($n))( |$)")
        Check "$n has a finished = 'LIVE done`$' phase" ($raw -match "(?s)'$([regex]::Escape($n))' = @\{.*?finished = 'LIVE done\`$'" -and $r.Phases.finished -eq 'LIVE done$')
        foreach ($h in 'PreLaunch', 'OnPoll', 'Judge') {
            Check "$n $h exists" ($r[$h] -and (Test-Path -LiteralPath (Join-Path $repo $r[$h])))
        }
    }
    $params = @(@($r.Params.Keys) + $tokens)
    $used = @([regex]::Matches($r.GameArgs, '\{(\w+)\}') | ForEach-Object { $_.Groups[1].Value })
    $unknown = @($used | Where-Object { $params -notcontains $_ })
    Check "$n GameArgs tokens are Params or vm-client-run tokens" ($unknown.Count -eq 0) ($unknown -join ',')
    $reserved = @(@($r.Params.Keys) | Where-Object { $_ -in 'data', 'out', 'save', 'savefile', 'savename', 'client', 'res', 'log', 'runid' })
    Check "$n has no Param named like a vm-client-run token" ($reserved.Count -eq 0) ($reserved -join ',')
    Check "$n has no phase named loading" (-not $r.Phases.ContainsKey('loading'))
}
$cat = $c.Runs['catalogue-export']
Check 'catalogue-export GameArgs carries -lattice-write-catalogue with an {out} path' ($cat.GameArgs -match '-lattice-write-catalogue \{out\}\\\S+')
Check 'catalogue-export GameArgs has no -lattice-live' ($cat.GameArgs -notmatch '-lattice-live')
Check 'catalogue-export DoneGlob is the catalogue file in {out}' ($cat.DoneGlob -eq '{out}\catalogue-vanilla.lcat')
Check 'catalogue-export has no hooks' (-not ($cat.PreLaunch -or $cat.OnPoll -or $cat.Judge))
Check 'catalogue-export is NoWorld' ([bool] $cat.NoWorld)
Check 'catalogue-export forbids Catalogue not written in Player.log' (@($cat.Pass.Forbid | Where-Object { $_.Regex -eq 'Catalogue not written' -and $_.In -eq 'Player.log' }).Count -eq 1)
$pluginPath = Join-Path $repo 'tests\Lattice.LiveChecks\Plugin.cs'
$liveRunPath = Join-Path $repo 'tests\Lattice.Game.Live\LiveRun.cs'
$pluginOk = Test-Path -LiteralPath $pluginPath
$liveRunOk = Test-Path -LiteralPath $liveRunPath
Check 'tests/Lattice.LiveChecks/Plugin.cs exists' $pluginOk $pluginPath
Check 'tests/Lattice.Game.Live/LiveRun.cs exists' $liveRunOk $liveRunPath
$pluginText = if ($pluginOk) { [IO.File]::ReadAllText($pluginPath) } else { '' }
$limitText = if ($liveRunOk) { Get-LimitSelection ([IO.File]::ReadAllText($liveRunPath)) } else { '' }
foreach ($n in $names) {
    # catalogue-export has no -lattice-live mode, so Get-WorldlessMode gives $null and the menu/limit checks skip it.
    $mode = Get-WorldlessMode $c.Runs[$n]
    if (-not $mode) { continue }
    Check "$n starts from the menu" (Test-ModeListed $pluginText $mode) "mode '$mode' is missing from tests/Lattice.LiveChecks/Plugin.cs"
    if ($c.Runs[$n].ExpectedMinutes -gt 4) {
        Check "$n has the long limit" (Test-ModeListed $limitText $mode) "mode '$mode' is missing from tests/Lattice.Game.Live/LiveRun.cs"
    }
}
Check 'no drive path in the file' ($raw -notmatch '[A-Za-z]:\\')
Check 'no .. in the file' (-not $raw.Contains('..'))
$about = @($c.Build.Extra)[0].About
Check 'Build.Extra.About holds About.xml' (Test-Path -LiteralPath (Join-Path $repo "$about\About.xml"))
Check 'Build.Extra.About holds the bepinex marker' (Test-Path -LiteralPath (Join-Path $repo "$about\bepinex"))
Write-Host "$bad failed"
exit $(if ($bad) { 1 } else { 0 })