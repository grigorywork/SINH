param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][int]$Seconds,
    [Parameter(Mandatory)][int]$Seed
)
$ErrorActionPreference = 'Stop'
$sourceRoot = (Resolve-Path $Source).Path
$reportRoot = (New-Item -ItemType Directory -Force $Output).FullName
$temp = Join-Path ([IO.Path]::GetTempPath()) ('sithi-pressure-' + [Guid]::NewGuid().ToString('N'))

function Start-Check([string]$Name, [string[]]$Arguments) {
    $argsText = ($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $process = Start-Process dotnet -WorkingDirectory $sourceRoot -ArgumentList $argsText -PassThru `
        -RedirectStandardOutput (Join-Path $reportRoot "$Name.log") -RedirectStandardError (Join-Path $reportRoot "$Name-errors.log")
    return @{ Name = $Name; Process = $process; StartedUtc = [DateTimeOffset]::UtcNow }
}

function Complete-Check($Check, [bool]$TimedOut = $false) {
    $Check.Process.WaitForExit()
    $result = @{
        Name = $Check.Name
        StartedUtc = $Check.StartedUtc.ToString('o')
        FinishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
        ExitCode = $Check.Process.ExitCode
        TimedOut = $TimedOut
        Log = $Check.Name + '.log'
    }
    Write-Host "$($Check.Name) exit=$($result.ExitCode)"
    return $result
}

Push-Location $sourceRoot
$checks = @()
$load = $null
try {
    git rev-parse HEAD | Set-Content (Join-Path $reportRoot 'commit.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the audited source.' }
    & ./scripts/Check-Windows.ps1
    $engine = (Resolve-Path 'tests/Sinh.Checks/bin/Release/net10.0/Sinh.Checks.dll').Path
    $wpf = (Resolve-Path 'tests/Sinh.WindowsChecks/bin/Release/net10.0-windows/win-x64/Sinh.WindowsChecks.dll').Path

    if ($Seconds -ge 18000) {
        $quiet = Start-Check 'benchmark-quiet' @($engine, '--benchmark', (Join-Path $reportRoot 'benchmark-quiet.json'))
        $checks += $quiet
        if (-not $quiet.Process.WaitForExit(600000) -or $quiet.Process.ExitCode -ne 0) { throw 'Quiet benchmark failed. See its log.' }
    }

    $logicalCores = [Environment]::ProcessorCount
    $cpuWorkers = [Math]::Max(1, [Math]::Min(8, $logicalCores - 1))
    $os = Get-CimInstance Win32_OperatingSystem
    $memoryMiB = [int][Math]::Floor([Math]::Min(4096, [Math]::Min($os.TotalVisibleMemorySize * 0.30 / 1024, $os.FreePhysicalMemory * 0.55 / 1024)) / 16) * 16
    if ($memoryMiB -lt 768) { throw 'Insufficient available memory for the pressure scenario.' }
    [ordered]@{
        LogicalCores = $logicalCores
        CpuWorkers = $cpuWorkers
        MemoryMiB = $memoryMiB
        TotalMemoryMiB = [Math]::Round($os.TotalVisibleMemorySize / 1024)
        DiskStreams = 2
        DiskMiBPerStream = 96
        Seconds = $Seconds
        Seed = $Seed
    } | ConvertTo-Json | Set-Content (Join-Path $reportRoot 'pressure-config.json')
    New-Item -ItemType Directory $temp | Out-Null
    Add-Type -Path (Join-Path $PSScriptRoot 'StressPressure.cs')
    $load = [StressPressure]::new($temp, $cpuWorkers, $memoryMiB)
    Write-Host "Pressure started with $cpuWorkers CPU workers, $memoryMiB MiB committed and two disk streams."
    $hostProcess = Get-Process -Id $PID
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $soak = Start-Check 'soak' @($engine, '--soak', "$Seconds", "$Seed", (Join-Path $reportRoot 'soak.json'))
    $checks += $soak
    $active = @()
    $wpfResults = @()
    $benchResults = @()
    $wpfIndex = 0
    $benchIndex = 0
    $nextWpf = 5
    $nextBench = 25
    $lastSample = 0
    while ($true) {
        $load.VerifyWorkers()
        $now = $clock.Elapsed.TotalSeconds
        $soak.Process.Refresh()
        if (-not $soak.Process.HasExited -and $now -gt $Seconds + 300) {
            throw 'The core process did not exit within five minutes of its planned deadline. Preserve the last check reports.'
        }
        $hostProcess.Refresh()
        if ($now - $lastSample -ge 10 -or $soak.Process.HasExited) {
            $healthy = -not $soak.Process.HasExited
            [ordered]@{
                ElapsedSeconds = $now
                Utc = [DateTimeOffset]::UtcNow.ToString('o')
                PressureCpuSeconds = $hostProcess.TotalProcessorTime.TotalSeconds
                PressureWorkingSetBytes = $hostProcess.WorkingSet64
                ReservedBytes = $load.ReservedBytes
                DiskReadBytes = $load.DiskReadBytes
                DiskWrittenBytes = $load.DiskWrittenBytes
                CoreCpuSeconds = $(if ($healthy) { $soak.Process.TotalProcessorTime.TotalSeconds })
                CoreWorkingSetBytes = $(if ($healthy) { $soak.Process.WorkingSet64 })
                CorePrivateBytes = $(if ($healthy) { $soak.Process.PrivateMemorySize64 })
            } | ConvertTo-Json -Compress | Add-Content (Join-Path $reportRoot 'pressure.jsonl')
            $lastSample = $now
        }

        $pending = @()
        foreach ($check in $active) {
            $check.Process.Refresh()
            $isWpf = $check.Name.StartsWith('wpf-')
            $budgetMinutes = if ($isWpf) { 5 } else { 40 }
            $timedOut = -not $check.Process.HasExited -and
                ([DateTimeOffset]::UtcNow - $check.StartedUtc).TotalMinutes -gt $budgetMinutes
            if ($timedOut) {
                Write-Warning "$($check.Name) exceeded $budgetMinutes minutes. The engine audit continues."
                try { $check.Process.Kill($true) }
                catch [InvalidOperationException] { if (-not $check.Process.HasExited) { throw } }
            }
            if ($check.Process.HasExited -or $timedOut) {
                $result = Complete-Check $check $timedOut
                if ($isWpf) { $wpfResults += $result }
                else { $benchResults += $result }
                ConvertTo-Json -InputObject $wpfResults -Depth 3 | Set-Content (Join-Path $reportRoot 'wpf-audit.json')
                ConvertTo-Json -InputObject $benchResults -Depth 3 | Set-Content (Join-Path $reportRoot 'benchmarks.json')
            } else {
                $pending += $check
            }
        }
        $active = $pending
        if ($soak.Process.HasExited) {
            if ($active.Count -eq 0) { break }
        } else {
            if ($now -ge $nextWpf) {
                $wpfIndex++
                $check = Start-Check "wpf-$wpfIndex" @($wpf)
                $checks += $check
                $active += $check
                $nextWpf += 900
            }
            if ($Seconds -ge 18000 -and $now -ge $nextBench) {
                $benchIndex++
                $check = Start-Check "benchmark-loaded-$benchIndex" @($engine, '--benchmark', (Join-Path $reportRoot "benchmark-loaded-$benchIndex.json"))
                $checks += $check
                $active += $check
                $nextBench += 3600
            }
        }
        Start-Sleep -Seconds 2
    }
    $end = Complete-Check $soak
    if ($end.ExitCode -ne 0 -or $wpfResults.Count -eq 0 -or
        @($wpfResults + $benchResults | Where-Object { $_.ExitCode -ne 0 -or $_.TimedOut }).Count -gt 0) {
        throw 'A core, WPF or benchmark check failed. See the attached reports.'
    }
} finally {
    try {
        foreach ($check in $checks) {
            if (-not $check.Process.HasExited) { $check.Process.Kill($true) }
            $check.Process.Dispose()
        }
        if ($null -ne $load) { $load.Dispose() }
    } finally {
        if (Test-Path $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
        Pop-Location
    }
}
