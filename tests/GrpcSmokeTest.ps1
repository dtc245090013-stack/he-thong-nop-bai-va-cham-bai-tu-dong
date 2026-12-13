param(
    [string]$BaseUrl = "http://localhost:5001",
    [switch]$ExpectGradingUnavailable,
    [int]$SubmissionId = 0,
    [int]$RepeatCount = 10
)

$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.Net.Http

$httpClient = New-Object System.Net.Http.HttpClient
$httpClient.Timeout = [TimeSpan]::FromSeconds(30)

function Invoke-HttpJson {
    param(
        [Parameter(Mandatory = $true)][string]$Method,
        [Parameter(Mandatory = $true)][string]$Path,
        [object]$Body = $null
    )

    $request = New-Object System.Net.Http.HttpRequestMessage(
        (New-Object System.Net.Http.HttpMethod($Method)),
        "$BaseUrl$Path"
    )
    $request.Headers.TryAddWithoutValidation("Accept", "application/json") | Out-Null

    if ($null -ne $Body) {
        $json = $Body | ConvertTo-Json -Depth 10 -Compress
        $request.Content = New-Object System.Net.Http.StringContent(
            $json,
            [System.Text.Encoding]::UTF8,
            "application/json"
        )
    }

    $response = $httpClient.SendAsync($request).GetAwaiter().GetResult()
    $rawText = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    $parsed = $null

    if (-not [string]::IsNullOrWhiteSpace($rawText) -and ($rawText.TrimStart().StartsWith("{") -or $rawText.TrimStart().StartsWith("["))) {
        try { $parsed = $rawText | ConvertFrom-Json } catch { }
    }

    $result = [PSCustomObject]@{
        StatusCode = [int]$response.StatusCode
        RawText    = $rawText
        Json       = $parsed
    }

    $request.Dispose()
    $response.Dispose()
    return $result
}

function Assert-Condition {
    param(
        [bool]$Condition,
        [string]$Message
    )
    if (-not $Condition) {
        throw "ASSERTION FAILED: $Message"
    }
}

try {
    if ($ExpectGradingUnavailable) {
        Write-Host "=== EDUSUBMIT WEEK 4 - TEST E (GRADING SERVICE UNAVAILABLE) ===" -ForegroundColor Yellow

        $targetId = $SubmissionId
        if ($targetId -le 0) {
            $assignments = @(Invoke-HttpJson -Method "GET" -Path "/api/assignments" | ForEach-Object { $_.Json })
            Assert-Condition ($assignments.Count -ge 1) "Expected at least 1 assignment to locate/create a submission"
            $created = Invoke-HttpJson -Method "POST" -Path "/api/assignments/$($assignments[0].id)/submissions" -Body @{
                studentCode   = "SV001"
                repositoryUrl = "https://github.com/example/edusubmit-week4-unavailable-check"
            }
            Assert-Condition ($created.StatusCode -eq 201) "Failed to create submission for Test E"
            $targetId = $created.Json.id
        }

        Write-Host "[Test E] Calling GET /api/submissions/$targetId/grading-readiness while Grading Service is stopped..." -ForegroundColor Cyan
        $unavailableRes = Invoke-HttpJson -Method "GET" -Path "/api/submissions/$targetId/grading-readiness"
        Assert-Condition ($unavailableRes.StatusCode -eq 503) "Expected HTTP 503 when Grading Service is stopped, got HTTP $($unavailableRes.StatusCode): $($unavailableRes.RawText)"
        Write-Host "PASS: HTTP 503 Service Unavailable returned -> $($unavailableRes.RawText)" -ForegroundColor Green

        $healthAfterError = Invoke-HttpJson -Method "GET" -Path "/health"
        Assert-Condition ($healthAfterError.StatusCode -eq 200 -and $healthAfterError.Json.status -eq "Healthy") "Submission API /health failed after gRPC error"
        Write-Host "PASS: Submission API remained healthy after Grading Service outage." -ForegroundColor Green
        return
    }

    Write-Host "=== EDUSUBMIT WEEK 4 - gRPC VERIFICATION (TESTS A, B, C, D, F) ===" -ForegroundColor Yellow

    # 1. Health check
    Write-Host "`n[1/7] GET /health on Submission API" -ForegroundColor Cyan
    $health = Invoke-HttpJson -Method "GET" -Path "/health"
    Assert-Condition ($health.StatusCode -eq 200 -and $health.Json.status -eq "Healthy") "Submission API /health failed: $($health.RawText)"
    Write-Host "PASS: HTTP 200 - service=$($health.Json.service), status=$($health.Json.status)" -ForegroundColor Green

    # Lấy bài tập đầu tiên để tạo dữ liệu kiểm thử có kiểm soát
    $assignmentsRes = Invoke-HttpJson -Method "GET" -Path "/api/assignments"
    Assert-Condition ($assignmentsRes.StatusCode -eq 200) "Expected HTTP 200 from /api/assignments"
    $assignments = @($assignmentsRes.Json)
    Assert-Condition ($assignments.Count -ge 1) "Expected at least 1 seeded assignment"
    $assignmentId = $assignments[0].id

    # 2. Test A - Bài nộp hợp lệ (GitHub HTTPS) -> READY
    Write-Host "`n[2/7] Test A - Valid submission (HTTPS GitHub) via REST -> gRPC -> Grading Service" -ForegroundColor Cyan
    $createValidRes = Invoke-HttpJson -Method "POST" -Path "/api/assignments/$assignmentId/submissions" -Body @{
        studentCode   = "SV001"
        repositoryUrl = "https://github.com/example/edusubmit-week4-grpc-ready"
    }
    Assert-Condition ($createValidRes.StatusCode -eq 201) "Expected HTTP 201 on creating valid submission, got $($createValidRes.StatusCode)"
    $validSubmissionId = $createValidRes.Json.id

    $readyRes = Invoke-HttpJson -Method "GET" -Path "/api/submissions/$validSubmissionId/grading-readiness"
    Assert-Condition ($readyRes.StatusCode -eq 200) "Expected HTTP 200 for valid submission readiness, got HTTP $($readyRes.StatusCode): $($readyRes.RawText)"
    Assert-Condition ($readyRes.Json.submissionId -eq $validSubmissionId) "Expected submissionId=$validSubmissionId, got $($readyRes.Json.submissionId)"
    Assert-Condition ($readyRes.Json.isReady -eq $true) "Expected isReady=true"
    Assert-Condition ($readyRes.Json.status -eq "READY") "Expected status='READY', got '$($readyRes.Json.status)'"
    Assert-Condition (-not [string]::IsNullOrWhiteSpace($readyRes.Json.message)) "Expected non-empty message"
    Assert-Condition ($null -ne $readyRes.Json.checkedAtUtc -and -not [string]::IsNullOrWhiteSpace("$($readyRes.Json.checkedAtUtc)")) "Expected checkedAtUtc timestamp"
    $checkedAtUtcIso = if ($readyRes.Json.checkedAtUtc -is [DateTime]) {
        $readyRes.Json.checkedAtUtc.ToUniversalTime().ToString("O")
    } else {
        ([DateTimeOffset]::Parse("$($readyRes.Json.checkedAtUtc)")).ToUniversalTime().ToString("O")
    }
    $passedChecks = @($readyRes.Json.passedChecks)
    $failedChecks = @($readyRes.Json.failedChecks)
    Assert-Condition ($passedChecks.Count -eq 5) "Expected 5 passedChecks, got $($passedChecks.Count)"
    Assert-Condition ($failedChecks.Count -eq 0) "Expected 0 failedChecks, got $($failedChecks.Count)"

    # Xác nhận bước kiểm tra không làm thay đổi trạng thái bài nộp trong SQL Server
    $submissionAfterCheck = Invoke-HttpJson -Method "GET" -Path "/api/submissions/$validSubmissionId"
    Assert-Condition ($submissionAfterCheck.StatusCode -eq 200) "Expected HTTP 200 on GET /api/submissions/$validSubmissionId"
    Assert-Condition ($submissionAfterCheck.Json.status -eq "Submitted") "Submission status should remain 'Submitted', got '$($submissionAfterCheck.Json.status)'"
    Assert-Condition ($null -eq $submissionAfterCheck.Json.score) "Submission score must remain null (no fake score)"
    Write-Host "PASS: submissionId=$validSubmissionId -> HTTP 200, isReady=true, status=READY, passed=$($passedChecks.Count), failed=0, checkedAtUtc=$checkedAtUtcIso" -ForegroundColor Green

    # 3. Test A2 - Đa nhà cung cấp Git (GitLab HTTPS) -> READY
    Write-Host "`n[3/7] Test A2 - Non-GitHub HTTPS provider (GitLab) -> READY" -ForegroundColor Cyan
    $createGitLabRes = Invoke-HttpJson -Method "POST" -Path "/api/assignments/$assignmentId/submissions" -Body @{
        studentCode   = "SV002"
        repositoryUrl = "https://gitlab.com/example/edusubmit-week4-grpc-ready"
    }
    Assert-Condition ($createGitLabRes.StatusCode -eq 201) "Expected HTTP 201 for GitLab submission"
    $gitlabSubId = $createGitLabRes.Json.id

    $gitlabReadyRes = Invoke-HttpJson -Method "GET" -Path "/api/submissions/$gitlabSubId/grading-readiness"
    Assert-Condition ($gitlabReadyRes.StatusCode -eq 200 -and $gitlabReadyRes.Json.isReady -eq $true -and $gitlabReadyRes.Json.status -eq "READY") "Expected READY for GitLab HTTPS repo: $($gitlabReadyRes.RawText)"
    Write-Host "PASS: submissionId=$gitlabSubId (gitlab.com) -> HTTP 200, isReady=true, status=READY" -ForegroundColor Green

    # 4. Test B - Submission không tồn tại -> HTTP 404
    Write-Host "`n[4/7] Test B - Non-existent submission ID (999999) -> HTTP 404" -ForegroundColor Cyan
    $notFoundRes = Invoke-HttpJson -Method "GET" -Path "/api/submissions/999999/grading-readiness"
    Assert-Condition ($notFoundRes.StatusCode -eq 404) "Expected HTTP 404 for submission 999999, got HTTP $($notFoundRes.StatusCode)"
    Write-Host "PASS: submissionId=999999 -> HTTP 404 Not Found" -ForegroundColor Green

    # 5. Test C - ID không hợp lệ (0 và số âm) -> HTTP 400
    Write-Host "`n[5/7] Test C - Invalid submission IDs (0 and -1) -> HTTP 400" -ForegroundColor Cyan
    $zeroRes = Invoke-HttpJson -Method "GET" -Path "/api/submissions/0/grading-readiness"
    Assert-Condition ($zeroRes.StatusCode -eq 400) "Expected HTTP 400 for submissionId=0, got HTTP $($zeroRes.StatusCode)"
    $negRes = Invoke-HttpJson -Method "GET" -Path "/api/submissions/-1/grading-readiness"
    Assert-Condition ($negRes.StatusCode -eq 400) "Expected HTTP 400 for submissionId=-1, got HTTP $($negRes.StatusCode)"
    Write-Host "PASS: submissionId=0 -> HTTP 400; submissionId=-1 -> HTTP 400" -ForegroundColor Green

    # 6. Test D - Bài nộp không đủ điều kiện (HTTP thay vì HTTPS) -> HTTP 200, isReady=false, NOT_READY
    Write-Host "`n[6/7] Test D - Not-ready submission (HTTP non-HTTPS URL) -> isReady=false, NOT_READY" -ForegroundColor Cyan
    $createHttpOnlyRes = Invoke-HttpJson -Method "POST" -Path "/api/assignments/$assignmentId/submissions" -Body @{
        studentCode   = "SV001"
        repositoryUrl = "http://github.com/example/edusubmit-week4-http-not-ready"
    }
    Assert-Condition ($createHttpOnlyRes.StatusCode -eq 201) "Expected HTTP 201 for controlled http:// submission"
    $httpOnlySubId = $createHttpOnlyRes.Json.id

    $notReadyRes = Invoke-HttpJson -Method "GET" -Path "/api/submissions/$httpOnlySubId/grading-readiness"
    Assert-Condition ($notReadyRes.StatusCode -eq 200) "Expected HTTP 200 for NOT_READY RPC result, got HTTP $($notReadyRes.StatusCode): $($notReadyRes.RawText)"
    Assert-Condition ($notReadyRes.Json.isReady -eq $false) "Expected isReady=false for http:// repo"
    Assert-Condition ($notReadyRes.Json.status -eq "NOT_READY") "Expected status='NOT_READY', got '$($notReadyRes.Json.status)'"
    $notReadyFailed = @($notReadyRes.Json.failedChecks)
    $notReadyPassed = @($notReadyRes.Json.passedChecks)
    Assert-Condition ($notReadyFailed.Count -ge 1) "Expected at least 1 failedCheck"
    Assert-Condition (($notReadyFailed -join " ") -match "HTTPS") "Expected failedChecks to mention HTTPS requirement, got: $($notReadyFailed -join '; ')"
    Assert-Condition ($notReadyPassed.Count -eq 4) "Expected 4 passedChecks, got $($notReadyPassed.Count)"
    Write-Host "PASS: submissionId=$httpOnlySubId -> HTTP 200, isReady=false, status=NOT_READY, failedChecks=[$($notReadyFailed -join '; ')]" -ForegroundColor Green

    # 7. Test F - Kiểm tra giao tiếp lặp lại ổn định
    Write-Host "`n[7/7] Test F - Repeated gRPC calls ($RepeatCount consecutive requests)" -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    for ($i = 1; $i -le $RepeatCount; $i++) {
        $loopRes = Invoke-HttpJson -Method "GET" -Path "/api/submissions/$validSubmissionId/grading-readiness"
        Assert-Condition ($loopRes.StatusCode -eq 200 -and $loopRes.Json.isReady -eq $true -and $loopRes.Json.status -eq "READY") "Repeated call #$i failed: HTTP $($loopRes.StatusCode) - $($loopRes.RawText)"
    }
    $sw.Stop()
    Write-Host "PASS: $RepeatCount/$RepeatCount consecutive RPC calls succeeded in $($sw.ElapsedMilliseconds) ms (avg $([Math]::Round($sw.ElapsedMilliseconds / [double]$RepeatCount, 1)) ms/req)" -ForegroundColor Green

    Write-Host "`nALL gRPC VERIFICATION CHECKS (A, A2, B, C, D, F) PASSED! (Valid SubmissionId=$validSubmissionId)" -ForegroundColor Green
}
finally {
    $httpClient.Dispose()
}
