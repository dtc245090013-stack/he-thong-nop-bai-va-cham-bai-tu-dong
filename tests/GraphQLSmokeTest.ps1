param(
    [string]$BaseUrl = "http://localhost:5001"
)

$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.Net.Http

$httpClient = New-Object System.Net.Http.HttpClient
$httpClient.Timeout = [TimeSpan]::FromSeconds(30)

function Invoke-HttpJson {
    param(
        [Parameter(Mandatory = $true)][string]$Method,
        [Parameter(Mandatory = $true)][string]$Path,
        [object]$Body = $null,
        [string]$Accept = "application/json"
    )

    $request = New-Object System.Net.Http.HttpRequestMessage(
        (New-Object System.Net.Http.HttpMethod($Method)),
        "$BaseUrl$Path"
    )

    if (-not [string]::IsNullOrWhiteSpace($Accept)) {
        $request.Headers.TryAddWithoutValidation("Accept", $Accept) | Out-Null
    }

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
        StatusCode  = [int]$response.StatusCode
        ContentType = if ($response.Content.Headers.ContentType) { $response.Content.Headers.ContentType.MediaType } else { "" }
        RawText     = $rawText
        Json        = $parsed
    }

    $request.Dispose()
    $response.Dispose()
    return $result
}

function Invoke-GraphQL {
    param(
        [Parameter(Mandatory = $true)][string]$Query,
        [hashtable]$Variables = $null
    )

    $payload = @{ query = $Query }
    if ($null -ne $Variables) {
        $payload.variables = $Variables
    }

    return Invoke-HttpJson -Method "POST" -Path "/graphql" -Body $payload -Accept "application/graphql-response+json, application/json"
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
    Write-Host "=== EDUSUBMIT WEEK 3 - REST & GRAPHQL VERIFICATION ===" -ForegroundColor Yellow

    # 1. Health check
    Write-Host "`n[1/10] GET /health" -ForegroundColor Cyan
    $health = Invoke-HttpJson -Method "GET" -Path "/health"
    Assert-Condition ($health.StatusCode -eq 200) "Expected HTTP 200 from /health, got $($health.StatusCode)"
    Assert-Condition ($health.Json.status -eq "Healthy") "Expected status 'Healthy'"
    Write-Host "PASS: HTTP 200 - service=$($health.Json.service), status=$($health.Json.status)" -ForegroundColor Green

    # 2. REST API: GET /api/assignments
    Write-Host "`n[2/10] REST GET /api/assignments" -ForegroundColor Cyan
    $restAssignments = Invoke-HttpJson -Method "GET" -Path "/api/assignments"
    Assert-Condition ($restAssignments.StatusCode -eq 200) "Expected HTTP 200 from /api/assignments"
    $restAssignmentList = @($restAssignments.Json)
    Assert-Condition ($restAssignmentList.Count -ge 1) "Expected at least 1 seeded assignment"
    $targetAssignment = $restAssignmentList[0]
    Write-Host "PASS: HTTP 200 - count=$($restAssignmentList.Count), firstId=$($targetAssignment.id), title='$($targetAssignment.title)'" -ForegroundColor Green

    # 3. REST API: POST/GET Submissions + validation (400) + not found (404)
    Write-Host "`n[3/10] REST POST/GET Submissions + 400/404 checks" -ForegroundColor Cyan
    $invalidRes = Invoke-HttpJson -Method "POST" -Path "/api/assignments/$($targetAssignment.id)/submissions" -Body @{
        studentCode   = ""
        repositoryUrl = "not-a-valid-url"
    }
    Assert-Condition ($invalidRes.StatusCode -eq 400) "Expected HTTP 400 for invalid submission payload, got $($invalidRes.StatusCode)"

    $notFoundAssignmentRes = Invoke-HttpJson -Method "POST" -Path "/api/assignments/999999/submissions" -Body @{
        studentCode   = "SV001"
        repositoryUrl = "https://github.com/example/nonexistent-assignment"
    }
    Assert-Condition ($notFoundAssignmentRes.StatusCode -eq 404) "Expected HTTP 404 for unknown assignment, got $($notFoundAssignmentRes.StatusCode)"

    $notFoundStudentPostRes = Invoke-HttpJson -Method "POST" -Path "/api/assignments/$($targetAssignment.id)/submissions" -Body @{
        studentCode   = "SV_NOT_EXIST"
        repositoryUrl = "https://github.com/example/nonexistent-student"
    }
    Assert-Condition ($notFoundStudentPostRes.StatusCode -eq 404) "Expected HTTP 404 for unknown studentCode, got $($notFoundStudentPostRes.StatusCode)"

    $notFoundSubRes = Invoke-HttpJson -Method "GET" -Path "/api/submissions/999999"
    Assert-Condition ($notFoundSubRes.StatusCode -eq 404) "Expected HTTP 404 for unknown submission, got $($notFoundSubRes.StatusCode)"

    $notFoundStudentRes = Invoke-HttpJson -Method "GET" -Path "/api/students/999999/submissions"
    Assert-Condition ($notFoundStudentRes.StatusCode -eq 404) "Expected HTTP 404 for unknown student, got $($notFoundStudentRes.StatusCode)"

    $createRes = Invoke-HttpJson -Method "POST" -Path "/api/assignments/$($targetAssignment.id)/submissions" -Body @{
        studentCode   = "SV001"
        repositoryUrl = "https://github.com/example/edusubmit-week3-test"
    }
    Assert-Condition ($createRes.StatusCode -eq 201) "Expected HTTP 201 on create submission, got $($createRes.StatusCode)"
    $createdSub = $createRes.Json
    Assert-Condition ($createdSub.id -gt 0) "Expected positive created submission ID"

    $restSubById = Invoke-HttpJson -Method "GET" -Path "/api/submissions/$($createdSub.id)"
    Assert-Condition ($restSubById.StatusCode -eq 200) "Expected HTTP 200 on GET /api/submissions/$($createdSub.id)"

    $restStudentSubs = Invoke-HttpJson -Method "GET" -Path "/api/students/$($createdSub.studentId)/submissions"
    Assert-Condition ($restStudentSubs.StatusCode -eq 200) "Expected HTTP 200 on GET /api/students/$($createdSub.studentId)/submissions"
    $restStudentSubList = @($restStudentSubs.Json)
    Assert-Condition ($restStudentSubList.Count -ge 1) "Expected at least 1 submission for studentId=$($createdSub.studentId)"
    Write-Host "PASS: REST 400/404 checks passed; created submissionId=$($createdSub.id), studentId=$($createdSub.studentId), totalStudentSubs=$($restStudentSubList.Count)" -ForegroundColor Green

    # 4. GraphQL SDL & Nitro IDE check
    Write-Host "`n[4/10] GraphQL SDL (/graphql?sdl) & Nitro IDE (GET /graphql)" -ForegroundColor Cyan
    $sdlResp = Invoke-HttpJson -Method "GET" -Path "/graphql?sdl" -Accept "text/plain"
    Assert-Condition ($sdlResp.StatusCode -eq 200) "Expected HTTP 200 from /graphql?sdl"
    Assert-Condition ($sdlResp.RawText -match "assignments:" -and $sdlResp.RawText -match "assignmentById" -and $sdlResp.RawText -match "submissionById" -and $sdlResp.RawText -match "studentSubmissions") "Expected all 4 query fields in GraphQL SDL"

    $ideResp = Invoke-HttpJson -Method "GET" -Path "/graphql" -Accept "text/html"
    Assert-Condition ($ideResp.StatusCode -eq 200 -and $ideResp.RawText -match "Nitro IDE") "Expected HTTP 200 with Nitro IDE HTML"
    Write-Host "PASS: SDL exposes all 4 queries; Nitro IDE responds HTTP 200" -ForegroundColor Green

    # 5. GraphQL Test A: assignments + data consistency vs REST
    Write-Host "`n[5/10] GraphQL Test A - assignments (full & selective fields)" -ForegroundColor Cyan
    $gqlAssignments = Invoke-GraphQL -Query @"
query {
  assignments {
    id
    title
    description
    dueDate
    createdAt
  }
}
"@
    Assert-Condition ($gqlAssignments.StatusCode -eq 200) "Expected HTTP 200 from GraphQL assignments"
    Assert-Condition ($null -eq $gqlAssignments.Json.errors) "GraphQL assignments returned errors: $($gqlAssignments.RawText)"
    $gqlAssignmentList = @($gqlAssignments.Json.data.assignments)
    Assert-Condition ($gqlAssignmentList.Count -eq $restAssignmentList.Count) "Assignment count mismatch: GraphQL=$($gqlAssignmentList.Count), REST=$($restAssignmentList.Count)"
    for ($i = 0; $i -lt $restAssignmentList.Count; $i++) {
        Assert-Condition ($gqlAssignmentList[$i].id -eq $restAssignmentList[$i].id) "Assignment[$i].id mismatch"
        Assert-Condition ($gqlAssignmentList[$i].title -eq $restAssignmentList[$i].title) "Assignment[$i].title mismatch"
        Assert-Condition ($gqlAssignmentList[$i].description -eq $restAssignmentList[$i].description) "Assignment[$i].description mismatch"
    }

    $gqlSelective = Invoke-GraphQL -Query "query { assignments { id title } }"
    Assert-Condition ($null -eq $gqlSelective.Json.errors) "Selective assignments query returned errors"
    $firstProps = @($gqlSelective.Json.data.assignments[0].PSObject.Properties.Name)
    Assert-Condition ($firstProps.Count -eq 2 -and ($firstProps -contains "id") -and ($firstProps -contains "title")) "Selective query should only return id and title"
    Write-Host "PASS: assignments matches REST ($($gqlAssignmentList.Count) items); selective query returns only requested fields [id, title]" -ForegroundColor Green

    # 6. GraphQL Test B: assignmentById (existing & not found)
    Write-Host "`n[6/10] GraphQL Test B - assignmentById (existing & not found)" -ForegroundColor Cyan
    $gqlAssignById = Invoke-GraphQL -Query @"
query {
  assignmentById(id: $($targetAssignment.id)) {
    id
    title
    description
    dueDate
    createdAt
  }
}
"@
    Assert-Condition ($gqlAssignById.StatusCode -eq 200 -and $null -eq $gqlAssignById.Json.errors) "GraphQL assignmentById failed: $($gqlAssignById.RawText)"
    Assert-Condition ($gqlAssignById.Json.data.assignmentById.id -eq $targetAssignment.id) "assignmentById id mismatch"
    Assert-Condition ($gqlAssignById.Json.data.assignmentById.title -eq $targetAssignment.title) "assignmentById title mismatch"

    $gqlAssignMissing = Invoke-GraphQL -Query "query { assignmentById(id: 999999) { id title } }"
    Assert-Condition ($gqlAssignMissing.StatusCode -eq 200 -and $null -eq $gqlAssignMissing.Json.errors) "GraphQL assignmentById(999999) returned errors"
    Assert-Condition ($null -eq $gqlAssignMissing.Json.data.assignmentById) "Expected null for nonexistent assignmentById"
    Write-Host "PASS: assignmentById($($targetAssignment.id)) returned '$($gqlAssignById.Json.data.assignmentById.title)'; assignmentById(999999) returned null" -ForegroundColor Green

    # 7. GraphQL Test C: submissionById (existing & not found) + consistency vs REST
    Write-Host "`n[7/10] GraphQL Test C - submissionById (existing & not found)" -ForegroundColor Cyan
    $gqlSubById = Invoke-GraphQL -Query @"
query {
  submissionById(id: $($createdSub.id)) {
    id
    assignmentId
    assignmentTitle
    studentId
    studentCode
    repositoryUrl
    submittedAt
    status
    score
    feedback
  }
}
"@
    Assert-Condition ($gqlSubById.StatusCode -eq 200 -and $null -eq $gqlSubById.Json.errors) "GraphQL submissionById failed: $($gqlSubById.RawText)"
    $gs = $gqlSubById.Json.data.submissionById
    $rs = $restSubById.Json
    Assert-Condition ($gs.id -eq $rs.id) "submissionById.id mismatch"
    Assert-Condition ($gs.assignmentId -eq $rs.assignmentId) "submissionById.assignmentId mismatch"
    Assert-Condition ($gs.assignmentTitle -eq $rs.assignmentTitle) "submissionById.assignmentTitle mismatch"
    Assert-Condition ($gs.studentId -eq $rs.studentId) "submissionById.studentId mismatch"
    Assert-Condition ($gs.studentCode -eq $rs.studentCode) "submissionById.studentCode mismatch"
    Assert-Condition ($gs.repositoryUrl -eq $rs.repositoryUrl) "submissionById.repositoryUrl mismatch"
    Assert-Condition ($gs.status -eq $rs.status) "submissionById.status mismatch"
    Assert-Condition ($gs.score -eq $rs.score) "submissionById.score mismatch"
    Assert-Condition ($gs.feedback -eq $rs.feedback) "submissionById.feedback mismatch"

    $gqlSubMissing = Invoke-GraphQL -Query "query { submissionById(id: 999999) { id status } }"
    Assert-Condition ($gqlSubMissing.StatusCode -eq 200 -and $null -eq $gqlSubMissing.Json.errors) "GraphQL submissionById(999999) returned errors"
    Assert-Condition ($null -eq $gqlSubMissing.Json.data.submissionById) "Expected null for nonexistent submissionById"
    Write-Host "PASS: submissionById($($createdSub.id)) matches REST field-by-field; submissionById(999999) returned null" -ForegroundColor Green

    # 8. GraphQL Test D: studentSubmissions + descending order + consistency vs REST
    Write-Host "`n[8/10] GraphQL Test D - studentSubmissions (order & consistency)" -ForegroundColor Cyan
    $gqlStudentSubs = Invoke-GraphQL -Query @"
query {
  studentSubmissions(studentId: $($createdSub.studentId)) {
    id
    assignmentId
    assignmentTitle
    studentId
    studentCode
    repositoryUrl
    submittedAt
    status
    score
    feedback
  }
}
"@
    Assert-Condition ($gqlStudentSubs.StatusCode -eq 200 -and $null -eq $gqlStudentSubs.Json.errors) "GraphQL studentSubmissions failed: $($gqlStudentSubs.RawText)"
    $gqlStudentSubList = @($gqlStudentSubs.Json.data.studentSubmissions)
    Assert-Condition ($gqlStudentSubList.Count -eq $restStudentSubList.Count) "studentSubmissions count mismatch: GraphQL=$($gqlStudentSubList.Count), REST=$($restStudentSubList.Count)"
    Assert-Condition ($gqlStudentSubList[0].id -eq $createdSub.id) "Most recent submission should be first (expected $($createdSub.id), got $($gqlStudentSubList[0].id))"
    for ($i = 1; $i -lt $gqlStudentSubList.Count; $i++) {
        $prevTime = [DateTimeOffset]::Parse($gqlStudentSubList[$i - 1].submittedAt)
        $currTime = [DateTimeOffset]::Parse($gqlStudentSubList[$i].submittedAt)
        Assert-Condition ($prevTime -ge $currTime) "studentSubmissions not sorted descending by submittedAt"
    }

    $gqlStudentMissing = Invoke-GraphQL -Query "query { studentSubmissions(studentId: 999999) { id } }"
    Assert-Condition ($gqlStudentMissing.StatusCode -eq 200 -and $null -eq $gqlStudentMissing.Json.errors) "studentSubmissions(999999) returned errors"
    Assert-Condition (@($gqlStudentMissing.Json.data.studentSubmissions).Count -eq 0) "Expected empty list for nonexistent studentId"
    Write-Host "PASS: studentSubmissions($($createdSub.studentId)) returned $($gqlStudentSubList.Count) items in descending order matching REST; studentId=999999 returned []" -ForegroundColor Green

    # 9. GraphQL combined query (multiple resources in 1 HTTP request)
    Write-Host "`n[9/10] GraphQL Combined Query (assignments + studentSubmissions in 1 request)" -ForegroundColor Cyan
    $gqlCombined = Invoke-GraphQL -Query @"
query {
  assignments {
    id
    title
  }
  studentSubmissions(studentId: $($createdSub.studentId)) {
    id
    assignmentTitle
    status
  }
}
"@
    Assert-Condition ($gqlCombined.StatusCode -eq 200 -and $null -eq $gqlCombined.Json.errors) "Combined query failed: $($gqlCombined.RawText)"
    Assert-Condition (@($gqlCombined.Json.data.assignments).Count -eq $restAssignmentList.Count) "Combined query assignments count mismatch"
    Assert-Condition (@($gqlCombined.Json.data.studentSubmissions).Count -eq $restStudentSubList.Count) "Combined query studentSubmissions count mismatch"
    Write-Host "PASS: Combined query returned both assignments and studentSubmissions in a single round-trip" -ForegroundColor Green

    # 10. GraphQL invalid field validation error check
    Write-Host "`n[10/10] GraphQL Invalid Query Validation Check" -ForegroundColor Cyan
    $gqlInvalid = Invoke-GraphQL -Query "query { assignments { id nonExistentField } }"
    Assert-Condition ($null -ne $gqlInvalid.Json -and $null -ne $gqlInvalid.Json.errors -and @($gqlInvalid.Json.errors).Count -ge 1) "Expected GraphQL validation error for unknown field, raw=$($gqlInvalid.RawText)"
    Write-Host "PASS: Unknown field properly rejected with GraphQL errors (HTTP $($gqlInvalid.StatusCode)): $($gqlInvalid.Json.errors[0].message)" -ForegroundColor Green

    Write-Host "`nALL 10 REST & GRAPHQL VERIFICATION CHECKS PASSED!" -ForegroundColor Green
}
finally {
    $httpClient.Dispose()
}
