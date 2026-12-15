# Windows PowerShell 5.1 eller PowerShell 7. Kør fra repo-roden. Kræver Docker (RabbitMQ via compose).
# Brug: powershell -ExecutionPolicy Bypass -File .\Run-Assignment3.ps1 -Scenario burst
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('normal', 'burst', 'sustained', 'backpressure', 'sustained-bp')]
    [string]$Scenario
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# Nominelle parametre. De faktiske rater måles i CSV-filerne (Windows-timeren er grov).
$scenarios = @{
    'normal'       = @{ Count = 60;  IntervalMs = 100; OutageMs = 0;     DelayMs = 50; Capacity = 0 }
    'burst'        = @{ Count = 300; IntervalMs = 100; OutageMs = 20000; DelayMs = 50; Capacity = 0 }
    'sustained'    = @{ Count = 600; IntervalMs = 25;  OutageMs = 0;     DelayMs = 50; Capacity = 0 }
    'backpressure' = @{ Count = 300; IntervalMs = 100; OutageMs = 20000; DelayMs = 50; Capacity = 20 }
    'sustained-bp' = @{ Count = 600; IntervalMs = 25;  OutageMs = 0;     DelayMs = 50; Capacity = 20 }
}
$p = $scenarios[$Scenario]
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$queue = "greenhouse.a3.$Scenario.$stamp"
$out = Join-Path $PSScriptRoot "evidence\a3\$Scenario-$stamp"
New-Item -ItemType Directory -Path $out -Force | Out-Null
$url = 'http://127.0.0.1:18000'

# Gem og gendan miljøvariabler, så din terminal ikke forurenes.
$envNames = 'GREENHOUSE_QUEUE', 'GREENHOUSE_URL', 'GREENHOUSE_QUEUE_CAPACITY',
            'GREENHOUSE_PROCESSING_DELAY_MS', 'GREENHOUSE_OUTAGE_MS',
            'GREENHOUSE_THROTTLE_BACKOFF_MS', 'GREENHOUSE_METRICS_DIR'
$oldEnv = @{}
foreach ($n in $envNames) { $oldEnv[$n] = [Environment]::GetEnvironmentVariable($n) }

$procs = New-Object 'System.Collections.Generic.List[System.Diagnostics.Process]'

function Start-App([string]$name, [string]$project, [string[]]$appArgs = @()) {
    $dll = Join-Path $PSScriptRoot "$project\bin\Debug\net10.0\$project.dll"
    $argList = @('"' + $dll + '"') + $appArgs
    $proc = Start-Process -FilePath 'dotnet' -ArgumentList $argList -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $out "$name.out.log") `
        -RedirectStandardError (Join-Path $out "$name.err.log")
    $procs.Add($proc)
    return $proc
}

function Wait-Until([scriptblock]$cond, [string]$what, [int]$seconds) {
    $until = (Get-Date).AddSeconds($seconds)
    do {
        try { if (& $cond) { return } } catch { }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $until)
    throw "Timeout: $what"
}

try {
    $env:GREENHOUSE_QUEUE = $queue
    $env:GREENHOUSE_URL = $url
    $env:GREENHOUSE_QUEUE_CAPACITY = "$($p.Capacity)"
    $env:GREENHOUSE_PROCESSING_DELAY_MS = "$($p.DelayMs)"
    $env:GREENHOUSE_OUTAGE_MS = "$($p.OutageMs)"
    $env:GREENHOUSE_THROTTLE_BACKOFF_MS = '500'
    $env:GREENHOUSE_METRICS_DIR = $out

    docker compose up -d --wait rabbitmq
    if ($LASTEXITCODE -ne 0) { throw 'docker compose failed' }
    dotnet build .\Greenhouse.slnx -c Debug -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }

    Write-Host "Scenario '$Scenario' -> $out"
    Start-App 'ingestion' 'Greenhouse.Ingestion' | Out-Null
    Wait-Until { (Invoke-WebRequest "$url/health" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 } 'Ingestion /health' 40
    Start-App 'consumer' 'Greenhouse.Consumer' | Out-Null
    Wait-Until { Select-String -Path (Join-Path $out 'consumer.out.log') -Pattern '^READY' -Quiet } 'Consumer READY' 40

    $sensor = Start-App 'sensor' 'Greenhouse.Sensor' @("$($p.Count)", "$($p.IntervalMs)")
    if (-not $sensor.WaitForExit(600000)) { throw 'Sensor timeout' }

    $messagesCsv = Join-Path $out 'messages.csv'
    Wait-Until { (@(Get-Content $messagesCsv).Count - 1) -ge $p.Count } "consumer processed $($p.Count) messages" 300
    Start-Sleep -Seconds 2   # lad dybdesampleren registrere en tom kø

    [ordered]@{ scenario = $Scenario; queue = $queue; parameters = $p } |
        ConvertTo-Json -Depth 4 | Set-Content (Join-Path $out 'scenario.json') -Encoding UTF8
    Write-Host "FÆRDIG. Evidens: $out"
}
finally {
    foreach ($proc in $procs) { if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force } }
    foreach ($n in $envNames) { [Environment]::SetEnvironmentVariable($n, $oldEnv[$n]) }
    $ErrorActionPreference = 'Continue'
    docker compose exec -T rabbitmq rabbitmqctl delete_queue $queue *> $null
}