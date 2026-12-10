param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][int]$Seconds,
    [Parameter(Mandatory)][int]$Seed,
    [Parameter(Mandatory)][ValidateSet("audit", "regression")][string]$Phase
)
$ErrorActionPreference = 'Stop'
$sourceRoot = (Resolve-Path $Source).Path
$reportRoot = (New-Item -ItemType Directory -Force $Output).FullName
Push-Location $sourceRoot
try {
    git rev-parse HEAD | Set-Content (Join-Path $reportRoot 'commit.txt')
    & ./scripts/Check-Windows.ps1
    $report = Join-Path $reportRoot ("$Phase.json")
    $stdout = Join-Path $reportRoot ("$Phase.log")
    $stderr = Join-Path $reportRoot ("$Phase-errors.log")
    $engine = Start-Process dotnet -WorkingDirectory $sourceRoot -ArgumentList @('run', '--no-build', '--project', 'tests/Sinh.Checks', '-c', 'Release', '--', '--soak',
        $Seconds, $Seed, ('"' + $report + '"')) -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    try {
        $passes = @()
        # Repeat WPF and background-scheduler scenarios while the engine is exercising transfers.
        while (-not $engine.WaitForExit(900000)) {
            $started = [DateTimeOffset]::UtcNow
            $index = $passes.Count + 1
            $runLog = Join-Path $reportRoot "wpf-$index.log"
            & dotnet run --no-build --project tests/Sinh.WindowsChecks -c Release 2>&1 | Tee-Object -FilePath $runLog
            $passes += [ordered]@{
                StartedUtc = $started.ToString('o')
                FinishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
                ExitCode = $LASTEXITCODE
                Log = [IO.Path]::GetFileName($runLog)
            }
            ConvertTo-Json -InputObject $passes -Depth 4 | Set-Content (Join-Path $reportRoot 'wpf-audit.json')
        }
        Get-Content $stdout -Tail 6
        $result = Get-Content -Raw $report | ConvertFrom-Json
        if (-not $result.Completed -or $result.DurationSeconds -lt $Seconds -or $engine.ExitCode -ne 0 -or
            @($passes | Where-Object { $_.ExitCode -ne 0 }).Count -gt 0) {
            throw 'The audit did not finish successfully. See the attached logs and reports.'
        }
    } finally {
        if (-not $engine.HasExited) { $engine.Kill($true) }
        $engine.Dispose()
    }
} finally {
    Pop-Location
}
