param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$results = @()
$commit = @{}
$executable = @{}
New-Item -ItemType Directory -Force (Split-Path -Parent $Output) | Out-Null
foreach ($build in @(@{ Name = 'baseline'; Root = $Baseline }, @{ Name = 'candidate'; Root = $Candidate })) {
    Push-Location $build.Root
    try {
        $commit[$build.Name] = git rev-parse HEAD
        & dotnet restore SINH.sln --locked-mode
        if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
        & dotnet build src/Sinh.App/Sinh.App.csproj --no-restore -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
        $executable[$build.Name] = (Resolve-Path src/Sinh.App/bin/Release/net10.0-windows/win-x64/SITHI.exe).Path
    } finally {
        Pop-Location
    }
}

$appData = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'SINH'
if (Test-Path -LiteralPath $appData) { throw 'Use an isolated Windows runner without an existing SITHI profile.' }
$fixture = Join-Path $env:RUNNER_TEMP ('sithi-idle-' + [Guid]::NewGuid())
New-Item -ItemType Directory $appData, $fixture | Out-Null
try {
    $pairs = @(foreach ($i in 1..32) {
        $source = Join-Path $fixture "source-$i"
        New-Item -ItemType Directory $source | Out-Null
        @{
            Id = [Guid]::NewGuid()
            Name = "USB $i"
            Source = $source
            Destination = (Join-Path $fixture "absent-$i")
            UsbId = [Guid]::NewGuid()
            UsbRelativePath = "sithi-idle-$i"
            AutoOnConnect = $true
            ApprovedRoots = 'idle-test-profile'
        }
    })
    $profile = @{ Pairs = $pairs; GroupPairs = $false } | ConvertTo-Json -Depth 5
    foreach ($name in @('baseline', 'candidate', 'candidate', 'baseline')) {
        $profile | Set-Content -Encoding utf8 (Join-Path $appData 'settings.json')
        $process = Start-Process -FilePath $executable[$name] -PassThru
        try {
            for ($i = 0; $i -lt 60; $i++) {
                Start-Sleep -Milliseconds 500
                $process.Refresh()
                if ($process.HasExited) { throw "SITHI $name exited at startup." }
                if ($process.MainWindowTitle -eq 'SITHI') { break }
            }
            if ($process.MainWindowTitle -ne 'SITHI') { throw "SITHI $name did not open its window." }
            Start-Sleep -Seconds 12
            $process.Refresh()
            $started = [DateTimeOffset]::UtcNow
            $cpuStart = $process.TotalProcessorTime.TotalMilliseconds
            $stopwatch = [Diagnostics.Stopwatch]::StartNew()
            $samples = @(foreach ($i in 1..20) {
                Start-Sleep -Seconds 6
                $process.Refresh()
                if ($process.HasExited) { throw "SITHI $name exited during measurement." }
                @{
                    ElapsedSeconds = $stopwatch.Elapsed.TotalSeconds
                    CpuMilliseconds = $process.TotalProcessorTime.TotalMilliseconds - $cpuStart
                    WorkingSetBytes = $process.WorkingSet64
                    PrivateBytes = $process.PrivateMemorySize64
                    Handles = $process.HandleCount
                }
            })
            $results += [ordered]@{
                Build = $name
                Commit = $commit[$name]
                StartedUtc = $started.ToString('o')
                EndedUtc = [DateTimeOffset]::UtcNow.ToString('o')
                Samples = $samples
            }
            @{
                Windows = [Environment]::OSVersion.VersionString
                Scenario = 'Foreground window, 32 configured offline USB volumes, no file changes'
                Results = $results
            } | ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8 $Output
            if (-not $process.CloseMainWindow() -or -not $process.WaitForExit(15000) -or $process.ExitCode -ne 0) {
                throw "SITHI $name did not close normally."
            }
        } finally {
            if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
            $process.Dispose()
        }
    }
} finally {
    Remove-Item -LiteralPath $appData, $fixture -Recurse -Force
}
