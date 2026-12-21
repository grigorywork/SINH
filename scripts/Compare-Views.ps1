param([int] $Seconds = 18000, [switch]$Preflight)
$ErrorActionPreference = 'Stop'
$root = (Get-Location).Path
$reports = New-Item -ItemType Directory -Force -Path ./evidence
$bin = @{}
foreach ($dir in 'before','after') {
    if (!$Preflight) {
        $bin[$dir] = (Resolve-Path "$dir/tests/Sinh.WindowsChecks/bin/Release/net10.0-windows/win-x64/Sinh.WindowsChecks.dll").Path
        continue
    }
    Copy-Item scripts/MeasureViews.cs "$dir/tests/Sinh.WindowsChecks/"
    Push-Location $dir
    $path = 'tests/Sinh.WindowsChecks/Program.cs'
    $source = Get-Content -Raw $path
    if (!$source.Contains('var task = RunAsync(app);')) { throw 'Entry point changed' }
    $source.Replace('var task = RunAsync(app);','var task = Environment.GetEnvironmentVariable("CASE") == null ? RunAsync(app) : MeasureViews.RunAsync(app);') | Set-Content $path
    git rev-parse HEAD | Set-Content "../evidence/$dir.txt"
    git diff --exit-code -- src
    if ($LASTEXITCODE) { throw 'App modified' }
    dotnet restore SINH.sln --locked-mode
    if ($LASTEXITCODE) { throw 'Restore failed' }
    dotnet build tests/Sinh.WindowsChecks -c Release --no-restore -warnaserror
    if ($LASTEXITCODE) { throw 'Build failed' }
    $bin[$dir] = (Resolve-Path 'tests/Sinh.WindowsChecks/bin/Release/net10.0-windows/win-x64/Sinh.WindowsChecks.dll').Path
    Pop-Location
}
function Invoke-Measure([string]$CaseName,[int]$Span,[string]$Label) {
    $env:CASE = $CaseName
    $env:VIEW_SECONDS = "$Span"
    $env:OUT_FILE = "$root/evidence/$Label-$CaseName.jsonl"
    dotnet $bin[$CaseName]
    if ($LASTEXITCODE) { throw "$CaseName measurement failed" }
    Remove-Item Env:CASE
}
function Invoke-Wpf([int]$Number) {
    dotnet $bin['after'] | Tee-Object -FilePath "$root/evidence/wpf-$Number.log"
    if ($LASTEXITCODE) { throw 'WPF check failed' }
}
if ($Preflight) {
    Invoke-Measure before 12 preflight
    Invoke-Measure after 12 preflight
    Invoke-Wpf 0
    return
}
$begin = [DateTimeOffset]::UtcNow
$timer = [Diagnostics.Stopwatch]::StartNew()
$cycle = 0
$checks = 0
$next = 300
do {
    $order = if ($cycle%2 -eq 0) { 'before','after' } else { 'after','before' }
    foreach ($version in $order) {
        $started = [DateTimeOffset]::UtcNow
        Invoke-Measure $version 60 "cycle-$cycle"
        [ordered]@{cycle=$cycle; build=$version; start=$started.ToString('o'); end=[DateTimeOffset]::UtcNow.ToString('o'); elapsed=$timer.Elapsed.TotalSeconds} |
            ConvertTo-Json -Compress | Add-Content "$root/evidence/passes.jsonl"
    }
    $cycle++
    if ($timer.Elapsed.TotalSeconds -ge $next) {
        $checks++
        Invoke-Wpf $checks
        $next += 900
    }
} while ($timer.Elapsed.TotalSeconds -lt $Seconds)
[ordered]@{start=$begin.ToString('o'); end=[DateTimeOffset]::UtcNow.ToString('o'); seconds=$timer.Elapsed.TotalSeconds; cycles=$cycle; wpf=$checks; completed=$true} |
    ConvertTo-Json | Tee-Object "$root/evidence/optimization.json"
