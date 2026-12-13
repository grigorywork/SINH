param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$reportRoot = (New-Item -ItemType Directory -Force $Output).FullName
$temp = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) ('sithi-ab-' + [Guid]::NewGuid().ToString('N')))
$load = $null
try {
    $sources = @{ baseline = (Resolve-Path $Baseline).Path; candidate = (Resolve-Path $Candidate).Path }
    $binaries = @{}
    $commits = @{}
    foreach ($label in 'baseline', 'candidate') {
        $source = $sources[$label]
        $commits[$label] = git -C $source rev-parse HEAD
        if ($LASTEXITCODE -ne 0) { throw "Cannot identify $label." }
        $project = Join-Path $temp.FullName $label
        Copy-Item (Join-Path $PSScriptRoot 'PressureComparison') $project -Recurse
        & dotnet build (Join-Path $project 'PressureComparison.csproj') -c Release --nologo -p:SithiSource="$source"
        if ($LASTEXITCODE -ne 0) { throw "Benchmark build failed for $label." }
        $binaries[$label] = Join-Path $project 'bin/Release/net10.0/PressureComparison.dll'
    }
    $commits | ConvertTo-Json | Set-Content (Join-Path $reportRoot 'commits.json')

    $pressureFolder = (New-Item -ItemType Directory (Join-Path $temp.FullName 'pressure')).FullName
    $cores = [Environment]::ProcessorCount
    $workers = [Math]::Max(1, [Math]::Min(8, $cores - 1))
    $os = Get-CimInstance Win32_OperatingSystem
    $memory = [int][Math]::Floor([Math]::Min(4096, [Math]::Min($os.TotalVisibleMemorySize * 0.30 / 1024, $os.FreePhysicalMemory * 0.55 / 1024)) / 16) * 16
    if ($memory -lt 768) { throw 'Insufficient available memory to match the original pressure profile.' }
    Add-Type -Path (Join-Path $PSScriptRoot 'StressPressure.cs')
    $load = [StressPressure]::new($pressureFolder, $workers, $memory)
    $hostProcess = Get-Process -Id $PID
    Start-Sleep -Seconds 3
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $sequence = 0
    foreach ($label in 'baseline', 'candidate', 'candidate', 'baseline') {
        $sequence++
        $load.VerifyWorkers()
        $order = if ($sequence -le 2) { 'direct-first' } else { 'packed-first' }
        $name = "$sequence-$label"
        Write-Host "Trial $name ($order)"
        $hostProcess.Refresh()
        $started = $clock.Elapsed.TotalSeconds
        $cpu = $hostProcess.TotalProcessorTime.TotalSeconds
        $written = $load.DiskWrittenBytes
        & dotnet $binaries[$label] (Join-Path $reportRoot "$name.json") $order 2>&1 |
            Tee-Object -FilePath (Join-Path $reportRoot "$name.log")
        if ($LASTEXITCODE -ne 0) { throw "Trial $name failed." }
        $duration = $clock.Elapsed.TotalSeconds - $started
        $hostProcess.Refresh()
        [ordered]@{
            Trial = $name
            Seconds = $duration
            Cores = $cores
            PressureCpuCores = ($hostProcess.TotalProcessorTime.TotalSeconds - $cpu) / $duration
            PressureWriteMiBPerSecond = ($load.DiskWrittenBytes - $written) / $duration / 1MB
            PressureWorkingSetMiB = $hostProcess.WorkingSet64 / 1MB
        } | ConvertTo-Json -Compress | Add-Content (Join-Path $reportRoot 'pressure.jsonl')
    }
    $load.VerifyWorkers()
} finally {
    try { if ($null -ne $load) { $load.Dispose() } }
    finally { Remove-Item -LiteralPath $temp.FullName -Recurse -Force }
}
