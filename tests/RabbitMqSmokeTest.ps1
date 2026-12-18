param(
    [string]$BaseUrl = "http://localhost:5001",
    [string]$RabbitMqHost = "localhost",
    [int]$RabbitMqPort = 5672,
    [int]$ManagementPort = 15672,
    [string]$MainQueue = "edusubmit.grading.requests",
    [string]$RetryQueue = "edusubmit.grading.requests.retry",
    [string]$DeadLetterQueue = "edusubmit.grading.requests.dlq",
    [ValidateSet("Full", "WorkerPaused", "WorkerResumed", "GradingDown", "BrokerDown", "BrokerRecovered")]
    [string]$Mode = "Full",
    [string]$CorrelationId = "",
    [int]$BatchCount = 5
)

$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.Net.Http

$httpClient = New-Object System.Net.Http.HttpClient
$httpClient.Timeout = [TimeSpan]::FromSeconds(30)

function Assert-Condition {
    param(
        [bool]$Condition,
        [string]$Message
    )
    if (-not $Condition) {
        throw "ASSERTION FAILED: $Message"
    }
}

function Invoke-HttpJson {
    param(
        [Parameter(Mandatory = $true)][string]$Method,
        [Parameter(Mandatory = $true)][string]$Path,
        [object]$Body = $null,
        [hashtable]$Headers = $null
    )

    $request = New-Object System.Net.Http.HttpRequestMessage(
        (New-Object System.Net.Http.HttpMethod($Method)),
        "$BaseUrl$Path"
    )
    $request.Headers.TryAddWithoutValidation("Accept", "application/json") | Out-Null

    if ($null -ne $Headers) {
        foreach ($key in $Headers.Keys) {
            $request.Headers.TryAddWithoutValidation($key, "$($Headers[$key])") | Out-Null
        }
    }

    if ($null -ne $Body) {
        $json = $Body | ConvertTo-Json -Depth 10 -Compress
        $request.Content = New-Object System.Net.Http.StringContent(
            $json,
            [System.Text.Encoding]::UTF8,
            "application/json"
        )
    }

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $response = $httpClient.SendAsync($request).GetAwaiter().GetResult()
    $sw.Stop()
    $rawText = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    $parsed = $null
    if (-not [string]::IsNullOrWhiteSpace($rawText) -and ($rawText.TrimStart().StartsWith("{") -or $rawText.TrimStart().StartsWith("["))) {
        try { $parsed = $rawText | ConvertFrom-Json } catch { }
    }

    $corrHeader = ""
    if ($response.Headers.Contains("X-Correlation-Id")) {
        $corrHeader = ($response.Headers.GetValues("X-Correlation-Id") | Select-Object -First 1)
    }

    $result = [PSCustomObject]@{
        StatusCode    = [int]$response.StatusCode
        ElapsedMs     = $sw.ElapsedMilliseconds
        CorrelationId = $corrHeader
        RawText       = $rawText
        Json          = $parsed
    }

    $request.Dispose()
    $response.Dispose()
    return $result
}

function Get-RabbitMqCtlPath {
    $cmd = Get-Command rabbitmqctl.bat -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $found = Get-ChildItem "C:\Program Files\RabbitMQ Server" -Recurse -Filter "rabbitmqctl.bat" -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($found) { return $found.FullName }

    throw "Could not find rabbitmqctl.bat. Ensure RabbitMQ Server is installed."
}

$rabbitMqCtl = Get-RabbitMqCtlPath

function Get-RabbitMqQueues {
    $lines = & $rabbitMqCtl list_queues -q --no-table-headers name durable messages_ready messages_unacknowledged messages consumers 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "rabbitmqctl list_queues failed: $($lines -join "`n")"
    }

    $map = @{}
    foreach ($line in $lines) {
        $trimmed = "$line".Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed)) { continue }
        $parts = $trimmed -split "\s+"
        if ($parts.Length -ge 6 -and $parts[0] -ne "name" -and $parts[2] -match '^\d+$') {
            $map[$parts[0]] = [PSCustomObject]@{
                Name      = $parts[0]
                Durable   = ($parts[1] -eq "true")
                Ready     = [int]$parts[2]
                Unacked   = [int]$parts[3]
                Total     = [int]$parts[4]
                Consumers = [int]$parts[5]
            }
        }
    }
    return $map
}

function Wait-Until {
    param(
        [scriptblock]$Condition,
        [int]$TimeoutSeconds = 20,
        [int]$PollMilliseconds = 400
    )

    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (& $Condition) {
            return $true
        }
        Start-Sleep -Milliseconds $PollMilliseconds
    }
    return (& $Condition)
}

function Get-SaPasswordFromEnv {
    $envPath = Join-Path (Get-Location) ".env"
    if (-not (Test-Path $envPath)) { return $null }
    $line = Get-Content $envPath | Where-Object { $_ -match '^\s*MSSQL_SA_PASSWORD\s*=' } | Select-Object -First 1
    if (-not $line) { return $null }
    return ($line -split '=', 2)[1].Trim().Trim('"').Trim("'")
}

function Invoke-OutboxQuery {
    param(
        [Parameter(Mandatory = $true)][string]$Sql
    )

    $saPassword = Get-SaPasswordFromEnv
    if ([string]::IsNullOrWhiteSpace($saPassword)) {
        return $null
    }

    $output = & docker exec edusubmit-sqlserver /opt/mssql-tools18/bin/sqlcmd `
        -S localhost -U sa -P $saPassword -d EduSubmitDb -C -h -1 -W -s "|" -Q $Sql 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "SQL Outbox query failed: $($output -join "`n")"
    }

    return @($output | Where-Object { -not [string]::IsNullOrWhiteSpace("$_") -and "$_".Trim() -notmatch '^\(\d+ rows? affected\)$' })
}

function Get-OutboxRowByCorrelationId {
    param([string]$CorrId)
    $safeCorr = $CorrId.Replace("'", "''")
    $rows = @(Invoke-OutboxQuery -Sql "SELECT TOP 1 Id, MessageId, AttemptCount, CASE WHEN PublishedAtUtc IS NULL THEN 'NULL' ELSE CONVERT(varchar(40), PublishedAtUtc, 127) END, CASE WHEN NextAttemptAtUtc IS NULL THEN 'NULL' ELSE CONVERT(varchar(40), NextAttemptAtUtc, 127) END, ISNULL(LEFT(LastError, 120), '') FROM OutboxMessages WHERE CorrelationId = '$safeCorr' ORDER BY Id DESC;")
    if ($rows.Count -eq 0 -or $null -eq $rows[0]) { return $null }
    $parts = "$($rows[0])".Split("|")
    if ($parts.Length -lt 6) { return $null }
    return [PSCustomObject]@{
        Id               = [long]$parts[0].Trim()
        MessageId        = $parts[1].Trim()
        AttemptCount     = [int]$parts[2].Trim()
        PublishedAtUtc   = $parts[3].Trim()
        NextAttemptAtUtc = $parts[4].Trim()
        LastError        = $parts[5].Trim()
    }
}

try {
    if ($Mode -eq "WorkerPaused") {
        Write-Host "=== TEST D (PART 1) - WORKER PAUSED: DURABLE QUEUE RETAINS MESSAGE ===" -ForegroundColor Yellow
        $queuesBefore = Get-RabbitMqQueues
        Assert-Condition ($queuesBefore.ContainsKey($MainQueue)) "Queue '$MainQueue' does not exist"
        Assert-Condition ($queuesBefore[$MainQueue].Consumers -eq 0) "Expected 0 consumers while Worker is stopped, got $($queuesBefore[$MainQueue].Consumers)"
        $readyBefore = $queuesBefore[$MainQueue].Ready

        $corr = if ([string]::IsNullOrWhiteSpace($CorrelationId)) { "test-d-paused-$([Guid]::NewGuid().ToString('N').Substring(0,8))" } else { $CorrelationId }
        $create = Invoke-HttpJson -Method "POST" -Path "/api/assignments/1/submissions" -Headers @{ "X-Correlation-Id" = $corr } -Body @{
            studentCode   = "SV001"
            repositoryUrl = "https://github.com/example/edusubmit-week5-worker-paused"
        }
        Assert-Condition ($create.StatusCode -eq 201) "Expected HTTP 201, got $($create.StatusCode): $($create.RawText)"

        $enqueued = Wait-Until -TimeoutSeconds 15 -Condition {
            $q = Get-RabbitMqQueues
            $q.ContainsKey($MainQueue) -and $q[$MainQueue].Ready -ge ($readyBefore + 1)
        }
        Assert-Condition $enqueued "Message was not retained in durable queue '$MainQueue' while Worker was stopped."
        $queuesAfter = Get-RabbitMqQueues
        Write-Host "PASS (Test D Part 1): submissionId=$($create.Json.id), correlationId=$corr -> durable queue '$MainQueue' Ready=$($queuesAfter[$MainQueue].Ready) (before=$readyBefore), Consumers=0" -ForegroundColor Green
        return
    }

    if ($Mode -eq "WorkerResumed") {
        Write-Host "=== TEST D (PART 2) - WORKER RESUMED: QUEUED MESSAGE PROCESSED ===" -ForegroundColor Yellow
        $drained = Wait-Until -TimeoutSeconds 20 -Condition {
            $q = Get-RabbitMqQueues
            $q.ContainsKey($MainQueue) -and $q[$MainQueue].Consumers -ge 1 -and $q[$MainQueue].Ready -eq 0 -and $q[$MainQueue].Unacked -eq 0
        }
        Assert-Condition $drained "Queue '$MainQueue' did not drain after Worker resumed."
        $qFinal = Get-RabbitMqQueues
        Write-Host "PASS (Test D Part 2): Worker reconnected (Consumers=$($qFinal[$MainQueue].Consumers)), queue '$MainQueue' drained (Ready=0, Unacked=0)." -ForegroundColor Green
        return
    }

    if ($Mode -eq "GradingDown") {
        Write-Host "=== TEST E - GRADING SERVICE DOWN: BOUNDED RETRY (3x) -> DLQ ===" -ForegroundColor Yellow
        $qBefore = Get-RabbitMqQueues
        Assert-Condition ($qBefore.ContainsKey($MainQueue) -and $qBefore[$MainQueue].Consumers -ge 1) "Worker must be running with >= 1 consumer on '$MainQueue'"
        $dlqBefore = if ($qBefore.ContainsKey($DeadLetterQueue)) { $qBefore[$DeadLetterQueue].Total } else { 0 }

        $corr = if ([string]::IsNullOrWhiteSpace($CorrelationId)) { "test-e-dlq-$([Guid]::NewGuid().ToString('N').Substring(0,8))" } else { $CorrelationId }
        $create = Invoke-HttpJson -Method "POST" -Path "/api/assignments/1/submissions" -Headers @{ "X-Correlation-Id" = $corr } -Body @{
            studentCode   = "SV001"
            repositoryUrl = "https://github.com/example/edusubmit-week5-grading-down-retry"
        }
        Assert-Condition ($create.StatusCode -eq 201) "Expected HTTP 201, got $($create.StatusCode)"
        Write-Host "Created submissionId=$($create.Json.id) (CorrelationId=$corr). Waiting for 3 TTL retries (~9s) -> DLQ..." -ForegroundColor Cyan

        $sawRetryQueue = Wait-Until -TimeoutSeconds 10 -PollMilliseconds 250 -Condition {
            $q = Get-RabbitMqQueues
            $q.ContainsKey($RetryQueue) -and $q[$RetryQueue].Total -ge 1
        }
        Write-Host "Observed message in retry queue '$RetryQueue': $sawRetryQueue" -ForegroundColor Cyan

        $movedToDlq = Wait-Until -TimeoutSeconds 30 -PollMilliseconds 500 -Condition {
            $q = Get-RabbitMqQueues
            $q.ContainsKey($DeadLetterQueue) `
                -and $q[$DeadLetterQueue].Total -ge ($dlqBefore + 1) `
                -and $q[$MainQueue].Ready -eq 0 `
                -and $q[$MainQueue].Unacked -eq 0 `
                -and $q[$RetryQueue].Total -eq 0
        }
        Assert-Condition $movedToDlq "Message did not move to DLQ '$DeadLetterQueue' after bounded retries."
        $qAfter = Get-RabbitMqQueues
        Write-Host "PASS (Test E): DLQ '$DeadLetterQueue' increased $dlqBefore -> $($qAfter[$DeadLetterQueue].Total); MainQueue Ready=0/Unacked=0; RetryQueue Total=0 (no infinite loop)." -ForegroundColor Green
        return
    }

    if ($Mode -eq "BrokerDown") {
        Write-Host "=== TEST F (PART 1) - RABBITMQ UNREACHABLE: OUTBOX RETAINS MESSAGE WITH BACKOFF ===" -ForegroundColor Yellow
        $health = Invoke-HttpJson -Method "GET" -Path "/health"
        Assert-Condition ($health.StatusCode -eq 200 -and $health.Json.status -eq "Healthy") "Submission API should still start and serve /health when RabbitMQ is unreachable."

        $corr = if ([string]::IsNullOrWhiteSpace($CorrelationId)) { "test-f-outbox-$([Guid]::NewGuid().ToString('N').Substring(0,8))" } else { $CorrelationId }
        $create = Invoke-HttpJson -Method "POST" -Path "/api/assignments/1/submissions" -Headers @{ "X-Correlation-Id" = $corr } -Body @{
            studentCode   = "SV001"
            repositoryUrl = "https://github.com/example/edusubmit-week5-broker-down"
        }
        Assert-Condition ($create.StatusCode -eq 201) "Submission POST should still return HTTP 201 via Transactional Outbox when RabbitMQ is unreachable, got $($create.StatusCode)"

        $recordedAttempt = Wait-Until -TimeoutSeconds 15 -Condition {
            $row = Get-OutboxRowByCorrelationId -CorrId $corr
            $null -ne $row -and $row.PublishedAtUtc -eq "NULL" -and $row.AttemptCount -ge 1 -and $row.NextAttemptAtUtc -ne "NULL"
        }
        Assert-Condition $recordedAttempt "Expected OutboxMessage for '$corr' to remain unpublished with AttemptCount >= 1 and exponential backoff NextAttemptAtUtc."
        $outboxRow = Get-OutboxRowByCorrelationId -CorrId $corr
        Write-Host "PASS (Test F Part 1): submissionId=$($create.Json.id), correlationId=$corr -> Outbox Id=$($outboxRow.Id), PublishedAtUtc=NULL, AttemptCount=$($outboxRow.AttemptCount), NextAttemptAtUtc=$($outboxRow.NextAttemptAtUtc), LastError='$($outboxRow.LastError)'" -ForegroundColor Green
        return
    }

    if ($Mode -eq "BrokerRecovered") {
        Write-Host "=== TEST F (PART 2) - RABBITMQ RECOVERED: PENDING OUTBOX PUBLISHED & CONSUMED ===" -ForegroundColor Yellow
        Assert-Condition (-not [string]::IsNullOrWhiteSpace($CorrelationId)) "Pass -CorrelationId from BrokerDown step."

        $published = Wait-Until -TimeoutSeconds 25 -Condition {
            $row = Get-OutboxRowByCorrelationId -CorrId $CorrelationId
            $null -ne $row -and $row.PublishedAtUtc -ne "NULL"
        }
        Assert-Condition $published "OutboxMessage for '$CorrelationId' was not published after RabbitMQ recovered."
        $outboxRow = Get-OutboxRowByCorrelationId -CorrId $CorrelationId

        $drained = Wait-Until -TimeoutSeconds 15 -Condition {
            $q = Get-RabbitMqQueues
            $q.ContainsKey($MainQueue) -and $q[$MainQueue].Ready -eq 0 -and $q[$MainQueue].Unacked -eq 0
        }
        Assert-Condition $drained "Worker did not drain '$MainQueue' after Outbox recovery publish."
        Write-Host "PASS (Test F Part 2): Outbox Id=$($outboxRow.Id) (CorrelationId=$CorrelationId) published at $($outboxRow.PublishedAtUtc) after $($outboxRow.AttemptCount) prior failed attempt(s), and queue drained to 0." -ForegroundColor Green
        return
    }

    Write-Host "=== EDUSUBMIT WEEK 5 - RABBITMQ & WORKER END-TO-END SMOKE TEST (TESTS A, B, C, G) ===" -ForegroundColor Yellow

    # Test A: RabbitMQ Connection, Management UI & Durable Queue Topology
    Write-Host "`n[1/5] Test A - RabbitMQ Connection (5672), Management UI (15672), Durable Queues & Consumer" -ForegroundColor Cyan
    $tcp5672 = Test-NetConnection -ComputerName $RabbitMqHost -Port $RabbitMqPort -WarningAction SilentlyContinue
    Assert-Condition ($tcp5672.TcpTestSucceeded) "RabbitMQ AMQP port ${RabbitMqHost}:${RabbitMqPort} is not reachable."

    $mgmtResp = Invoke-WebRequest -Uri "http://${RabbitMqHost}:${ManagementPort}/" -UseBasicParsing -TimeoutSec 10
    Assert-Condition ($mgmtResp.StatusCode -eq 200) "RabbitMQ Management UI returned HTTP $($mgmtResp.StatusCode)"

    $queues = Get-RabbitMqQueues
    Assert-Condition ($queues.ContainsKey($MainQueue) -and $queues[$MainQueue].Durable) "Main queue '$MainQueue' must exist and be durable."
    Assert-Condition ($queues.ContainsKey($RetryQueue) -and $queues[$RetryQueue].Durable) "Retry queue '$RetryQueue' must exist and be durable."
    Assert-Condition ($queues.ContainsKey($DeadLetterQueue) -and $queues[$DeadLetterQueue].Durable) "DLQ '$DeadLetterQueue' must exist and be durable."
    Assert-Condition ($queues[$MainQueue].Consumers -ge 1) "Expected at least 1 active consumer on '$MainQueue', got $($queues[$MainQueue].Consumers)."
    $dlqBaseline = $queues[$DeadLetterQueue].Total
    Write-Host "PASS: Port $RabbitMqPort open, Management UI HTTP 200, Durable queues OK ($MainQueue consumers=$($queues[$MainQueue].Consumers), $RetryQueue, $DeadLetterQueue total=$dlqBaseline)" -ForegroundColor Green

    # Test B: REST POST Submission -> SQL Server + Outbox + RabbitMQ Publish (non-blocking)
    Write-Host "`n[2/5] Test B - POST Submission -> SQL Server + Transactional Outbox + Async RabbitMQ Publish" -ForegroundColor Cyan
    $corrValid = "week5-ready-$([Guid]::NewGuid().ToString('N').Substring(0,8))"
    $postValid = Invoke-HttpJson -Method "POST" -Path "/api/assignments/1/submissions" -Headers @{ "X-Correlation-Id" = $corrValid } -Body @{
        studentCode   = "SV001"
        repositoryUrl = "https://github.com/example/edusubmit-week5-rmq-ready"
    }
    Assert-Condition ($postValid.StatusCode -eq 201) "Expected HTTP 201, got $($postValid.StatusCode): $($postValid.RawText)"
    Assert-Condition ($postValid.Json.id -gt 0) "Expected positive submissionId"
    Assert-Condition ($postValid.CorrelationId -eq $corrValid) "Expected X-Correlation-Id header '$corrValid', got '$($postValid.CorrelationId)'"
    $validSubId = $postValid.Json.id

    $outboxPublished = Wait-Until -TimeoutSeconds 15 -Condition {
        $row = Get-OutboxRowByCorrelationId -CorrId $corrValid
        $null -ne $row -and $row.PublishedAtUtc -ne "NULL"
    }
    Assert-Condition $outboxPublished "OutboxMessage for '$corrValid' was not published to RabbitMQ within timeout."
    $outboxValid = Get-OutboxRowByCorrelationId -CorrId $corrValid
    Write-Host "PASS: HTTP 201 in $($postValid.ElapsedMs) ms, submissionId=$validSubId, Outbox Id=$($outboxValid.Id), MessageId=$($outboxValid.MessageId), PublishedAtUtc=$($outboxValid.PublishedAtUtc)" -ForegroundColor Green

    # Test C1: Worker Consumes READY -> Calls gRPC -> Manual ACK -> Queue Drained & DB Unchanged
    Write-Host "`n[3/5] Test C1 - Worker Consumes READY Message -> gRPC Check -> Manual ACK" -ForegroundColor Cyan
    $drainedValid = Wait-Until -TimeoutSeconds 15 -Condition {
        $q = Get-RabbitMqQueues
        $q[$MainQueue].Ready -eq 0 -and $q[$MainQueue].Unacked -eq 0 -and $q[$RetryQueue].Total -eq 0
    }
    Assert-Condition $drainedValid "Queue '$MainQueue' did not drain cleanly after READY submission."

    $subCheck = Invoke-HttpJson -Method "GET" -Path "/api/submissions/$validSubId"
    Assert-Condition ($subCheck.StatusCode -eq 200) "GET /api/submissions/$validSubId failed"
    Assert-Condition ($subCheck.Json.status -eq "Submitted") "Submission status must remain 'Submitted', got '$($subCheck.Json.status)'"
    Assert-Condition ($null -eq $subCheck.Json.score) "Submission score must remain null (no fake score)"
    Write-Host "PASS: Queue '$MainQueue' drained (Ready=0, Unacked=0); SQL Server submission $validSubId remains Status=Submitted, Score=null." -ForegroundColor Green

    # Test C2: Business NOT_READY -> ACKed without retry or DLQ
    Write-Host "`n[4/5] Test C2 - Business NOT_READY (http:// URL) -> Worker ACKs Without Retry or DLQ" -ForegroundColor Cyan
    $corrNotReady = "week5-notready-$([Guid]::NewGuid().ToString('N').Substring(0,8))"
    $postNotReady = Invoke-HttpJson -Method "POST" -Path "/api/assignments/1/submissions" -Headers @{ "X-Correlation-Id" = $corrNotReady } -Body @{
        studentCode   = "SV002"
        repositoryUrl = "http://github.com/example/edusubmit-week5-rmq-notready"
    }
    Assert-Condition ($postNotReady.StatusCode -eq 201) "Expected HTTP 201 for http:// submission"

    $notReadyOutboxPublished = Wait-Until -TimeoutSeconds 15 -Condition {
        $row = Get-OutboxRowByCorrelationId -CorrId $corrNotReady
        $null -ne $row -and $row.PublishedAtUtc -ne "NULL"
    }
    Assert-Condition $notReadyOutboxPublished "OutboxMessage for NOT_READY submission was not published."

    $drainedNotReady = Wait-Until -TimeoutSeconds 15 -Condition {
        $q = Get-RabbitMqQueues
        $q[$MainQueue].Ready -eq 0 -and $q[$MainQueue].Unacked -eq 0 -and $q[$RetryQueue].Total -eq 0
    }
    Assert-Condition $drainedNotReady "Queue did not drain after NOT_READY submission."
    $qAfterNotReady = Get-RabbitMqQueues
    Assert-Condition ($qAfterNotReady[$DeadLetterQueue].Total -eq $dlqBaseline) "NOT_READY must NOT route to DLQ (before=$dlqBaseline, after=$($qAfterNotReady[$DeadLetterQueue].Total))."
    Write-Host "PASS: submissionId=$($postNotReady.Json.id) (NOT_READY) ACKed cleanly without retry or DLQ (DLQ total=$dlqBaseline)." -ForegroundColor Green

    # Test G: Batch of independent submissions
    Write-Host "`n[5/5] Test G - Repeated Batch ($BatchCount independent submissions) Stability & No Unacked Leak" -ForegroundColor Cyan
    $batchCorrs = @()
    $batchSubIds = @()
    for ($i = 1; $i -le $BatchCount; $i++) {
        $corr = "week5-batch-$i-$([Guid]::NewGuid().ToString('N').Substring(0,6))"
        $student = if ($i % 2 -eq 0) { "SV002" } else { "SV001" }
        $repo = if ($i % 2 -eq 0) { "https://gitlab.com/example/edusubmit-batch-$i" } else { "https://github.com/example/edusubmit-batch-$i" }
        $res = Invoke-HttpJson -Method "POST" -Path "/api/assignments/1/submissions" -Headers @{ "X-Correlation-Id" = $corr } -Body @{
            studentCode   = $student
            repositoryUrl = $repo
        }
        Assert-Condition ($res.StatusCode -eq 201) "Batch submission #$i failed with HTTP $($res.StatusCode)"
        $batchCorrs += $corr
        $batchSubIds += $res.Json.id
    }

    foreach ($corr in $batchCorrs) {
        $ok = Wait-Until -TimeoutSeconds 20 -Condition {
            $row = Get-OutboxRowByCorrelationId -CorrId $corr
            $null -ne $row -and $row.PublishedAtUtc -ne "NULL"
        }
        Assert-Condition $ok "Batch OutboxMessage for '$corr' was not published."
    }

    $batchDrained = Wait-Until -TimeoutSeconds 20 -Condition {
        $q = Get-RabbitMqQueues
        $q[$MainQueue].Ready -eq 0 -and $q[$MainQueue].Unacked -eq 0 -and $q[$RetryQueue].Total -eq 0
    }
    Assert-Condition $batchDrained "Queue '$MainQueue' did not drain all $BatchCount batch messages."
    $qFinal = Get-RabbitMqQueues
    Assert-Condition ($qFinal[$DeadLetterQueue].Total -eq $dlqBaseline) "Unexpected DLQ message during healthy batch test."
    Write-Host "PASS: $BatchCount/$BatchCount submissions (IDs: $($batchSubIds -join ', ')) published via Outbox and processed cleanly (Ready=0, Unacked=0, DLQ unchanged=$dlqBaseline)." -ForegroundColor Green

    Write-Host "`nALL RABBITMQ END-TO-END CHECKS (A, B, C1, C2, G) PASSED!" -ForegroundColor Green
}
finally {
    $httpClient.Dispose()
}
