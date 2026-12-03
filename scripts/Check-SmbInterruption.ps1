$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$report = Join-Path $root 'artifacts/smb-validation'
New-Item -ItemType Directory -Force $report | Out-Null
$token = [Guid]::NewGuid().ToString('N')
$fixture = Join-Path ([IO.Path]::GetTempPath()) "sithi-smb-$token"
$shareDirectory = Join-Path $fixture 'share'
$share = "sithi-$token"
$destination = "\\localhost\$share\copy"
$account = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$client = $null
$shareCreated = $false

function Add-TestShare {
    New-SmbShare -Name $share -Path $shareDirectory -FullAccess $account | Out-Null
    $script:shareCreated = $true
}

function Remove-TestShare {
    if ($script:shareCreated) {
        Remove-SmbShare -Name $share -Force
        $script:shareCreated = $false
    }
}

function Wait-ForSignal([string]$Name) {
    $deadline = [DateTime]::UtcNow.AddSeconds(80)
    while (-not (Test-Path -LiteralPath (Join-Path $fixture $Name))) {
        if ($client.HasExited) { throw "The SMB client exited before $Name. Review the client logs." }
        if ([DateTime]::UtcNow -ge $deadline) { throw "Timed out waiting for $Name." }
        Start-Sleep -Milliseconds 100
    }
}

Push-Location $root
try {
    dotnet restore tests/Sinh.Checks --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    dotnet build tests/Sinh.Checks -c Release --no-restore --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    New-Item -ItemType Directory -Path (Join-Path $shareDirectory 'copy') -Force | Out-Null
    Add-TestShare
    $arguments = @('run', '--no-build', '--project', 'tests/Sinh.Checks', '-c', 'Release', '--',
        '--smb-interruption', ('"' + $fixture + '"'), ('"' + $destination + '"'))
    $client = Start-Process dotnet -ArgumentList $arguments -WorkingDirectory $root -PassThru `
        -RedirectStandardOutput (Join-Path $report 'client.log') -RedirectStandardError (Join-Path $report 'errors.log')
    Wait-ForSignal 'ready-to-disconnect'
    $partial = @(Get-ChildItem -LiteralPath (Join-Path $shareDirectory 'copy') -Filter '.sinh-*.tmp' -File)
    if ($partial.Count -ne 1) { throw 'The client did not create the expected transfer temporary.' }
    Write-Host "Cutting SMB after $(Get-Content -LiteralPath (Join-Path $fixture 'ready-to-disconnect')) bytes of a 4 MiB transfer."
    Remove-TestShare
    New-Item -ItemType File -Path (Join-Path $fixture 'disconnected') | Out-Null
    Wait-ForSignal 'failure-observed'
    Add-TestShare
    New-Item -ItemType File -Path (Join-Path $fixture 'reconnected') | Out-Null
    if (-not $client.WaitForExit(120000) -or $client.ExitCode -ne 0) { throw 'The recovery check failed.' }
} finally {
    if ($client) {
        if (-not $client.HasExited) { $client.Kill($true); $client.WaitForExit() }
        $client.Dispose()
    }
    try { Remove-TestShare } finally {
        if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force }
        foreach ($name in 'client.log', 'errors.log') {
            $file = Join-Path $report $name
            if (Test-Path -LiteralPath $file) { Get-Content -LiteralPath $file }
        }
        Pop-Location
    }
}
