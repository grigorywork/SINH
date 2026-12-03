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
    $project = Join-Path $PSScriptRoot '../tests/IdleWatchFixture'
    dotnet build $project -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Fixture build failed.' }
    $settingsPath = Join-Path $appData 'settings.json'
    foreach ($name in @('baseline', 'candidate', 'candidate', 'baseline')) {
        Get-ChildItem -LiteralPath $appData -Force | Remove-Item -Recurse -Force
        Get-ChildItem -LiteralPath $fixture -Force | Remove-Item -Recurse -Force
        dotnet run --no-build -c Release --project $project -- $fixture $settingsPath
        if ($LASTEXITCODE -ne 0) { throw 'Fixture setup failed.' }
        $process = Start-Process -FilePath $executable[$name] -PassThru
        try {
            for ($i = 0; $i -lt 60; $i++) {
                Start-Sleep -Milliseconds 500
                $process.Refresh()
                if ($process.HasExited) { throw "SITHI $name exited at startup." }
                if ($process.MainWindowTitle -eq 'SITHI') { break }
            }
            if ($process.MainWindowTitle -ne 'SITHI') { throw "SITHI $name did not open its window." }
            $ready = [Diagnostics.Stopwatch]::StartNew()
            do {
                $states = @(Get-ChildItem -LiteralPath (Join-Path $appData 'state') -Filter '*.json' -ErrorAction SilentlyContinue)
                if ($states.Count -eq 16) { break }
                if ($ready.Elapsed.TotalSeconds -gt 180) { throw "Startup did not confirm all 16 watched pairs for $name." }
                Start-Sleep -Seconds 1
                if ($process.HasExited) { throw "SITHI $name exited before confirming all watched pairs." }
            } while ($true)
            Start-Sleep -Seconds 12
            $before = @(Get-ChildItem -LiteralPath (Join-Path $appData 'state') -Filter '*.json' |
                Sort-Object Name | ForEach-Object { "$($_.Name)|$($_.LastWriteTimeUtc.Ticks)" })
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
            $ended = [DateTimeOffset]::UtcNow
            $after = @(Get-ChildItem -LiteralPath (Join-Path $appData 'state') -Filter '*.json' |
                Sort-Object Name | ForEach-Object { "$($_.Name)|$($_.LastWriteTimeUtc.Ticks)" })
            if (Compare-Object $before $after) { throw "Idle baseline files were rewritten by $name." }
            $probe = Join-Path $fixture 'source-16/new-save.txt'
            $copy = Join-Path $fixture 'target-16/new-save.txt'
            $save = [Diagnostics.Stopwatch]::StartNew()
            Set-Content -LiteralPath $probe -Value 'new saved content after measurement'
            do {
                if ((Test-Path -LiteralPath $copy) -and
                    ((Get-FileHash -LiteralPath $copy).Hash -eq (Get-FileHash -LiteralPath $probe).Hash)) { break }
                if ($save.Elapsed.TotalSeconds -gt 30) { throw "The live watcher did not copy the new save for $name." }
                Start-Sleep -Milliseconds 200
            } while ($true)
            $results += [ordered]@{
                Build = $name
                Commit = $commit[$name]
                StartedUtc = $started.ToString('o')
                EndedUtc = $ended.ToString('o')
                SaveCopiedSeconds = $save.Elapsed.TotalSeconds
                ConfirmedPairs = $states.Count
                Samples = $samples
            }
            @{
                Windows = [Environment]::OSVersion.VersionString
                Scenario = 'Foreground WPF, 16 confirmed local pairs, both roots watched, no file changes during samples'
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
