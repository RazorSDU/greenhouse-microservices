# Windows PowerShell 5.1 or PowerShell 7. Run from a normal terminal, not the NuGet console.
# Requires Docker Compose broker already running. Tests use an isolated queue and port 18000.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$run = 'run-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$evidence = Join-Path $PSScriptRoot "evidence\$run"
New-Item -ItemType Directory -Path $evidence -Force | Out-Null
$queue = "greenhouse.assignment1.$run"
$url = 'http://127.0.0.1:18000'
$oldQueue = $env:GREENHOUSE_QUEUE
$oldUrl = $env:GREENHOUSE_URL
$env:GREENHOUSE_QUEUE = $queue
$env:GREENHOUSE_URL = $url
$auth = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes('greenhouse:greenhouse-local'))
$headers = @{ Authorization = "Basic $auth" }
$queueUrl = "http://127.0.0.1:15672/api/queues/%2F/$queue"
$children = New-Object 'System.Collections.Generic.List[System.Diagnostics.Process]'
$result = [ordered]@{ status = 'FAIL'; queue = $queue; url = $url; checks = [ordered]@{} }

function Assert-True($condition, [string]$message) {
    if (-not $condition) { throw $message }
}
function Wait-Until([scriptblock]$condition, [string]$message, [int]$seconds = 60) {
    $until = (Get-Date).AddSeconds($seconds)
    $lastError = $null
    do {
        try { if (& $condition) { return }; $lastError = $null }
        catch { $lastError = $_.Exception.Message }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $until)
    $detail = if ($lastError) { "; last error: $lastError" } else { '' }
    throw "Timed out: $message$detail"
}
function Get-QueueState {
    # Query the broker directly instead of relying on sampled management API statistics.
    $lines = @(& docker compose exec -T rabbitmq rabbitmqctl -q list_queues --no-table-headers name messages_ready messages_unacknowledged consumers)
    $code = $LASTEXITCODE
    if ($code -ne 0) { throw "rabbitmqctl list_queues failed (exit code $code)." }
    $pattern = '^' + [regex]::Escape($queue) + '\s+(\d+)\s+(\d+)\s+(\d+)\s*$'
    foreach ($line in $lines) {
        if ($line -match $pattern) {
            $state = [pscustomobject]@{
                messages_ready = [int]$Matches[1]
                messages_unacknowledged = [int]$Matches[2]
                consumers = [int]$Matches[3]
            }
            $state | ConvertTo-Json -Compress | Add-Content -Encoding UTF8 (Join-Path $evidence 'queue-checks.log')
            return $state
        }
    }
    throw "Test queue $queue not found in rabbitmqctl output."
}
function Test-Queue([int]$ready, [int]$unacked, [int]$consumers) {
    $q = Get-QueueState
    return ($null -ne $q.messages_ready -and $null -ne $q.messages_unacknowledged -and
        $null -ne $q.consumers -and $q.messages_ready -eq $ready -and
        $q.messages_unacknowledged -eq $unacked -and $q.consumers -eq $consumers)
}
function Snapshot {
    $q = Get-QueueState
    [ordered]@{ ready = $q.messages_ready; unacknowledged = $q.messages_unacknowledged; consumers = $q.consumers }
}
function Start-App([string]$project, [string]$name, [string]$appArguments = '') {
    $dll = Join-Path $PSScriptRoot "$project\bin\Debug\net10.0\$project.dll"
    $p = Start-Process -FilePath $dotnet -ArgumentList ('"{0}" {1}' -f $dll, $appArguments) `
        -WorkingDirectory $PSScriptRoot -RedirectStandardOutput (Join-Path $evidence "$name.out.log") `
        -RedirectStandardError (Join-Path $evidence "$name.err.log") -PassThru -NoNewWindow
    $children.Add($p)
    return $p
}
function Stop-App($process) {
    if ($null -ne $process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id -Force
        $process.WaitForExit()
    }
}
function Read-Events([string]$name, [string]$prefix) {
    $path = Join-Path $evidence "$name.out.log"
    if (Test-Path $path) {
        Get-Content $path | Where-Object { $_.StartsWith("$prefix ") } | ForEach-Object {
            $_.Substring($prefix.Length + 1) | ConvertFrom-Json
        }
    }
}
function Send-Readings([int]$count, [string]$name) {
    # The sensor is a short-lived console program. Invoke it directly so
    # Windows PowerShell reliably captures its native exit code in LASTEXITCODE.
    # Each sensor HTTP request already has a 10-second timeout.
    $dll = Join-Path $PSScriptRoot 'Greenhouse.Sensor\bin\Debug\net10.0\Greenhouse.Sensor.dll'
    $stdout = Join-Path $evidence "$name.out.log"
    $stderr = Join-Path $evidence "$name.err.log"
    & $dotnet $dll $count 100 1> $stdout 2> $stderr
    $sensorExitCode = $LASTEXITCODE
    Assert-True ($null -ne $sensorExitCode -and $sensorExitCode -eq 0) "Sensor $name failed (exit code: $sensorExitCode; see logs)."
    $events = @(Read-Events $name 'ACCEPTED')
    Assert-True ($events.Count -eq $count) "Expected $count accepted readings."
    return $events
}
function Assert-Matching($accepted, $processed) {
    Assert-True ($accepted.Count -eq $processed.Count) 'Accepted and processed counts differ.'
    $seen = @{}
    foreach ($r in $accepted) {
        Assert-True (-not $seen.ContainsKey([string]$r.readingId)) 'Duplicate accepted ID.'
        $seen[[string]$r.readingId] = $r
    }
    foreach ($r in $processed) {
        $id = [string]$r.readingId
        Assert-True ($seen.ContainsKey($id)) "Unexpected or repeated processed ID $id."
        $expected = $seen[$id]
        Assert-True ($r.sensorId -ceq $expected.sensorId -and $r.temperatureC -eq $expected.temperatureC -and
            $r.recordedAt -eq $expected.recordedAt) "Payload mismatch for $id."
        $seen.Remove($id) | Out-Null
    }
    Assert-True ($seen.Count -eq 0) 'Missing processed IDs.'
}
try {
    $dotnet = (Get-Command dotnet -CommandType Application).Source
    $result.dotnet = (& $dotnet --version | Out-String).Trim()
    $overview = Invoke-RestMethod -Uri 'http://127.0.0.1:15672/api/overview' -Headers $headers -TimeoutSec 5
    $result.rabbitmq = $overview.rabbitmq_version
    & $dotnet build Greenhouse.slnx --nologo | Tee-Object -FilePath (Join-Path $evidence 'build.log')
    Assert-True ($LASTEXITCODE -eq 0) 'Build failed.'
    $result.checks.Build = 'PASS'
    # Avoid accidentally testing an existing server on the test port.
    $probe = New-Object Net.Sockets.TcpClient
    try { $probe.Connect('127.0.0.1',18000) } catch { }
    $occupied = $probe.Connected
    $probe.Dispose()
    Assert-True (-not $occupied) 'Port 18000 is occupied. Close the other process first.'

    $ingestion = Start-App 'Greenhouse.Ingestion' 'ingestion'
    Wait-Until { (Invoke-WebRequest -UseBasicParsing -Uri "$url/health" -TimeoutSec 2).StatusCode -eq 200 } 'ingestion startup'
    Assert-True (-not $ingestion.HasExited) 'Ingestion exited.'
    $consumer = Start-App 'Greenhouse.Consumer' 'consumer-normal'
    Wait-Until { Test-Queue 0 0 1 } 'consumer online, fresh queue empty'
    $a1 = @(Send-Readings 3 'sensor-normal')
    Wait-Until { @(Read-Events 'consumer-normal' 'PROCESSED').Count -eq 3 -and (Test-Queue 0 0 1) } 'normal delivery'
    $p1 = @(Read-Events 'consumer-normal' 'PROCESSED')
    Assert-Matching $a1 $p1
    $result.checks.A1 = [ordered]@{ status = 'PASS'; accepted = $a1.Count; processed = $p1.Count; broker = (Snapshot) }
    Write-Host 'PASS A1: normal delivery (3 accepted, 3 processed)'

    Stop-App $consumer
    Wait-Until { Test-Queue 0 0 0 } 'consumer stopped and queue empty'
    $a2 = @(Send-Readings 5 'sensor-offline')
    Wait-Until { Test-Queue 5 0 0 } 'five queued readings, zero consumers'
    $result.checks.A2 = [ordered]@{ status = 'PASS'; accepted = $a2.Count; broker = (Snapshot) }
    Write-Host 'PASS A2: 5 accepted while consumer offline; 5 queued'

    $consumer2 = Start-App 'Greenhouse.Consumer' 'consumer-restarted'
    Wait-Until { @(Read-Events 'consumer-restarted' 'PROCESSED').Count -ge 5 } 'five processed readings after restart'
    Wait-Until { Test-Queue 0 0 1 } 'restart: broker empty, no unacknowledged messages, one consumer'
    $p2 = @(Read-Events 'consumer-restarted' 'PROCESSED')
    Assert-Matching $a2 $p2
    $result.checks.A3 = [ordered]@{ status = 'PASS'; processed = $p2.Count; broker = (Snapshot) }
    Assert-Matching @($a1 + $a2) @($p1 + $p2)
    $result.checks.A4 = [ordered]@{ status = 'PASS'; accepted = 8; processed = 8; missing = 0; unexpectedOrRepeated = 0; payloadsMatch = $true }
    Write-Host 'PASS A3/A4: 5 processed after restart; all 8 IDs and payloads match'

    # Contract rejection: the server must return 400, not publish invalid readings.
    $badBodies = @(
        '{"sensorId":"sensor-1","temperatureC":23,"recordedAt":"2026-12-07T08:00:00Z"}',
        '{"readingId":"00000000-0000-0000-0000-000000000000","sensorId":"sensor-1","temperatureC":23,"recordedAt":"2026-12-07T08:00:00Z"}',
        '{"readingId":"d0a25281-bfed-4bdb-84de-88bd773adab9","sensorId":" ","temperatureC":23,"recordedAt":"2026-12-07T08:00:00Z"}',
        '{"readingId":"d0a25281-bfed-4bdb-84de-88bd773adab9","sensorId":"sensor-1","temperatureC":23,"recordedAt":"invalid"}',
        '{"readingId":"d0a25281-bfed-4bdb-84de-88bd773adab9","sensorId":"sensor-1","temperatureC":23,"recordedAt":"2026-12-07T08:00:00"}',
        '{"readingId":"d0a25281-bfed-4bdb-84de-88bd773adab9","sensorId":"sensor-1","temperatureC":"not-a-number","recordedAt":"2026-12-07T08:00:00Z"}'
    )
    # Stop consumer to ensure any erroneously published invalid message remains visible in queue.
    Stop-App $consumer2
    Wait-Until { Test-Queue 0 0 0 } 'consumer stopped before validation tests'
    foreach ($body in $badBodies) {
        $code = 0
        try {
            $code = [int](Invoke-WebRequest -UseBasicParsing -Uri "$url/readings" -Method Post `
                -ContentType 'application/json' -Body $body -TimeoutSec 10).StatusCode
        } catch {
            if ($null -eq $_.Exception.Response) { throw }
            $code = [int]$_.Exception.Response.StatusCode
        }
        Assert-True ($code -eq 400) "Expected HTTP 400, got $code for $body"
    }
    # Direct broker query after all synchronous HTTP responses have returned.
    Assert-True (Test-Queue 0 0 0) 'Invalid readings reached the broker.'
    $result.checks.A5 = [ordered]@{ status = 'PASS'; rejected = $badBodies.Count; expectedHttpStatus = 400; broker = (Snapshot) }
    Write-Host 'PASS A5: six invalid requests rejected; queue unchanged'
    $result.status = 'PASS'
} catch {
    $result.error = $_.Exception.Message
    Write-Host "FAIL: $($result.error)" -ForegroundColor Red
} finally {
    foreach ($child in $children) { try { Stop-App $child } catch { Write-Warning $_ } }
    if ($result.status -eq 'PASS') {
        try { Invoke-RestMethod -Uri $queueUrl -Method Delete -Headers $headers -TimeoutSec 5 | Out-Null }
        catch { Write-Warning 'Test queue could not be removed; delete it manually if desired.' }
    }
    $env:GREENHOUSE_QUEUE = $oldQueue
    $env:GREENHOUSE_URL = $oldUrl
    $result | ConvertTo-Json -Depth 10 | Set-Content -Encoding UTF8 (Join-Path $evidence 'result.json')
    Write-Host "Evidence: $evidence"
}
if ($result.status -ne 'PASS') { exit 1 }
exit 0
