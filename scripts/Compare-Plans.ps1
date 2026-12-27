param([int]$Seconds = 18000, [int]$Span = 15)
$ErrorActionPreference = 'Stop'
if ($Seconds -lt 1 -or $Span -lt 1) { throw 'Duration must be positive.' }
$root = (Get-Location).Path
$out = (New-Item -ItemType Directory -Path 'evidence' -Force).FullName
$bin = @{}
foreach ($dir in 'before','after') {
    $source = (Resolve-Path $dir).Path
    git -C $dir rev-parse HEAD | Set-Content "$out/$dir.txt"
    if ($LASTEXITCODE) { throw "Cannot identify $dir" }
    git -C $dir diff --exit-code HEAD -- src tests
    if ($LASTEXITCODE) { throw "Modified checkout $dir" }
    $probe = Join-Path $root "probe-$dir"
    Copy-Item scripts/PlanProbe $probe -Recurse
    dotnet build (Join-Path $probe 'PlanProbe.csproj') -c Release --nologo -warnaserror "-p:SithiSource=$source"
    if ($LASTEXITCODE) { throw "Unable to build $dir measurements." }
    $bin[$dir] = Join-Path $probe 'bin/Release/net10.0/PlanProbe.dll'
}
& ./after/scripts/Check-Windows.ps1
if ($LASTEXITCODE) { throw 'Windows validation failed.' }
$wpf = (Resolve-Path 'after/tests/Sinh.WindowsChecks/bin/Release/net10.0-windows/win-x64/Sinh.WindowsChecks.dll').Path
function Measure-PlanPass([string]$Build, [int]$Number, [int]$Duration) {
    $name = "cycle-$Number-$Build"
    $start = [DateTimeOffset]::UtcNow
    dotnet $bin[$Build] "$out/$name.json" "$Duration" "$Number" | Tee-Object -FilePath "$out/$name.log" | Out-Host
    if ($LASTEXITCODE) { throw "Probe $name failed." }
    $end = [DateTimeOffset]::UtcNow
    $data = Get-Content -Raw "$out/$name.json" | ConvertFrom-Json
    $measured = ($data.rows | Measure-Object -Property seconds -Sum).Sum
    if ($data.rows.Count -ne 6 -or $measured -lt (6 * $Duration) -or $measured -gt ($end - $start).TotalSeconds + 0.1) { throw 'Invalid measurement span' }
    [ordered]@{cycle=$Number; build=$Build; start=$start.ToString('o'); end=$end.ToString('o'); seconds=$measured} |
        ConvertTo-Json -Compress | Add-Content "$out/passes.jsonl"
    return $measured
}
function Test-PlanPair([int]$Number) {
    $left = (Get-Content -Raw "$out/cycle-$Number-before.json" | ConvertFrom-Json).rows
    $right = (Get-Content -Raw "$out/cycle-$Number-after.json" | ConvertFrom-Json).rows
    for ($i=0; $i -lt 6; $i++) {
        $fields = 'name','SourceBytes','DestinationBytes','DestinationChanged','expected'
        $a = $left[$i] | Select-Object -Property $fields | ConvertTo-Json -Depth 10 -Compress
        $b = $right[$i] | Select-Object -Property $fields | ConvertTo-Json -Depth 10 -Compress
        if ($a -cne $b) { throw "Different operations in cycle $Number scenario $i." }
    }
}
foreach ($version in 'before','after') { $null = Measure-PlanPass $version -1 1 }
Test-PlanPair -1
$begin = [DateTimeOffset]::UtcNow
$timer = [Diagnostics.Stopwatch]::StartNew()
$cycle = 0
$checks = 0
$next = [Math]::Min(300, $Seconds)
$measured = 0.0
do {
    $order = if (($cycle % 2) -eq 0) { 'before','after' } else { 'after','before' }
    foreach ($version in $order) {
        $measured += Measure-PlanPass $version $cycle $Span
    }
    Test-PlanPair $cycle
    $cycle++
    if ($measured -ge $next) {
        $checks++
        dotnet $wpf 2> "$out/wpf-$checks-errors.log" | Tee-Object -FilePath "$out/wpf-$checks.log"
        if ($LASTEXITCODE) { throw "WPF $checks failed" }
        $next += 900
    }
    Write-Host "Measured $measured of $Seconds seconds; complete pairs $cycle"
} while ($measured -lt $Seconds)
[ordered]@{start=$begin.ToString('o'); end=[DateTimeOffset]::UtcNow.ToString('o'); seconds=$measured;
    wall=$timer.Elapsed.TotalSeconds; cycles=$cycle; wpf=$checks; completed=$true} |
    ConvertTo-Json | Tee-Object -FilePath "$out/optimization.json"
