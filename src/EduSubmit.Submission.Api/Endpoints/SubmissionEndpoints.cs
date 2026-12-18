
using EduSubmit.Grading.Contracts;
using EduSubmit.Messaging.Contracts;
using EduSubmit.Submission.Api.Contracts;
using EduSubmit.Submission.Api.Data;
using EduSubmit.Submission.Api.Messaging;
using EduSubmit.Submission.Api.Models;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using SubmissionEntity = EduSubmit.Submission.Api.Models.Submission;

namespace EduSubmit.Submission.Api.Endpoints;

public static class SubmissionEndpoints
{
    public static IEndpointRouteBuilder MapSubmissionEndpoints(
        this IEndpointRouteBuilder app)
    {
        app.MapPost(
                "/api/assignments/{assignmentId:int}/submissions",
                CreateSubmissionAsync)
            .WithName("CreateSubmission")
            .WithTags("Submissions")
            .WithSummary("Sinh viên nộp bài tập");

        app.MapGet(
                "/api/submissions/{submissionId:int}",
                GetSubmissionAsync)
            .WithName("GetSubmission")
            .WithTags("Submissions")
            .WithSummary("Tra cứu một bài nộp");

        app.MapGet(
                "/api/submissions/{submissionId:int}/grading-readiness",
                CheckSubmissionGradingReadinessAsync)
            .WithName("CheckSubmissionGradingReadiness")
            .WithTags("Submissions")
            .WithSummary("Kiểm tra mức độ sẵn sàng chấm bài của bài nộp qua gRPC");

        app.MapGet(
                "/api/students/{studentId:int}/submissions",
                GetStudentSubmissionsAsync)
            .WithName("GetStudentSubmissions")
            .WithTags("Submissions")
            .WithSummary("Tra cứu bài nộp theo sinh viên");

        return app;
    }

    private static async Task<IResult> CreateSubmissionAsync(
        int assignmentId,
        CreateSubmissionRequest request,
        HttpContext httpContext,
        AppDbContext db,
        OutboxSignal outboxSignal,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var errors = ValidateRequest(request);

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var assignment = await db.Assignments
            .FirstOrDefaultAsync(
                x => x.Id == assignmentId,
                cancellationToken);

        if (assignment is null)
        {
            return Results.NotFound(new
            {
                message = $"Không tìm thấy bài tập có ID {assignmentId}."
            });
        }

        var studentCode = request.StudentCode!.Trim();

        var student = await db.Students
            .FirstOrDefaultAsync(
                x => x.StudentCode == studentCode,
                cancellationToken);

        if (student is null)
        {
            return Results.NotFound(new
            {
                message = $"Không tìm thấy sinh viên có mã {studentCode}."
            });
        }

        var submittedAtUtc = DateTimeOffset.UtcNow;
        var correlationId = ResolveCorrelationId(httpContext);

        var submission = new SubmissionEntity
        {
            AssignmentId = assignment.Id,
            Assignment = assignment,
            StudentId = student.Id,
            Student = student,
            RepositoryUrl = request.RepositoryUrl!.Trim(),
            SubmittedAt = submittedAtUtc,
            Status = SubmissionStatus.Submitted
        };

        var messageId = Guid.NewGuid();

        // Lưu Submission và OutboxMessage trong cùng một SQL Server transaction
        // để tránh lỗi dual-write (bài nộp đã lưu nhưng mất message khi RabbitMQ gián đoạn).
        await using var transaction = await db.Database
            .BeginTransactionAsync(cancellationToken);

        db.Submissions.Add(submission);
        await db.SaveChangesAsync(cancellationToken);

        var gradingRequested = new SubmissionGradingRequested
        {
            MessageId = messageId,
            CorrelationId = correlationId,
            SubmissionId = submission.Id,
            AssignmentId = assignment.Id,
            StudentCode = student.StudentCode,
            RepositoryUrl = submission.RepositoryUrl,
            OccurredAtUtc = submittedAtUtc,
            SchemaVersion = SubmissionGradingRequested.CurrentSchemaVersion
        };

        var outboxMessage = new OutboxMessage
        {
            MessageId = gradingRequested.MessageId,
            MessageType = SubmissionGradingRequested.MessageTypeName,
            Payload = gradingRequested.ToJson(),
            OccurredAtUtc = gradingRequested.OccurredAtUtc,
            CorrelationId = gradingRequested.CorrelationId
        };

        db.OutboxMessages.Add(outboxMessage);
        await db.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        // Đánh thức OutboxPublisherBackgroundService xử lý bất đồng bộ (HTTP response không phải chờ Worker).
        outboxSignal.NotifyNewMessage();

        httpContext.Response.Headers["X-Correlation-Id"] = correlationId;

        loggerFactory.CreateLogger(
                "EduSubmit.Submission.Api.SubmissionEndpoints")
            .LogInformation(
                "Created submission {SubmissionId} for assignment {AssignmentId} by student {StudentCode} and queued OutboxMessage {MessageId} (CorrelationId={CorrelationId}).",
                submission.Id,
                assignment.Id,
                student.StudentCode,
                messageId,
                correlationId);

        var response = ToResponse(
            submission,
            assignment,
            student);

        return Results.Created(
            $"/api/submissions/{submission.Id}",
            response);
    }

    private static string ResolveCorrelationId(HttpContext httpContext)
    {
        if (httpContext.Request.Headers.TryGetValue("X-Correlation-Id", out var headerValues))
        {
            var candidate = headerValues.ToString().Trim();
            if (!string.IsNullOrEmpty(candidate))
            {
                return candidate.Length <= 100 ? candidate : candidate[..100];
            }
        }

        return Guid.NewGuid().ToString("N");
    }

    private static async Task<IResult> GetSubmissionAsync(
        int submissionId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var submission = await db.Submissions
            .AsNoTracking()
            .Include(x => x.Assignment)
            .Include(x => x.Student)
            .FirstOrDefaultAsync(
                x => x.Id == submissionId,
                cancellationToken);

        if (submission is null)
        {
            return Results.NotFound(new
            {
                message = $"Không tìm thấy bài nộp có ID {submissionId}."
            });
        }

        return Results.Ok(
            ToResponse(
                submission,
                submission.Assignment,
                submission.Student));
    }

    private static async Task<IResult> CheckSubmissionGradingReadinessAsync(
        int submissionId,
        AppDbContext db,
        GradingReadiness.GradingReadinessClient gradingClient,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (submissionId <= 0)
        {
            return Results.BadRequest(new
            {
                message = "SubmissionId phải là số nguyên dương lớn hơn 0."
            });
        }

        var submission = await db.Submissions
            .AsNoTracking()
            .Where(x => x.Id == submissionId)
            .Select(x => new
            {
                x.Id,
                x.AssignmentId,
                x.Student.StudentCode,
                x.RepositoryUrl
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (submission is null)
        {
            return Results.NotFound(new
            {
                message = $"Không tìm thấy bài nộp có ID {submissionId}."
            });
        }

        var logger = loggerFactory.CreateLogger(
            "EduSubmit.Submission.Api.SubmissionEndpoints");

        var grpcRequest = new CheckSubmissionReadinessRequest
        {
            SubmissionId = submission.Id,
            AssignmentId = submission.AssignmentId,
            StudentCode = submission.StudentCode,
            RepositoryUrl = submission.RepositoryUrl
        };

        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);

            var grpcResponse = await gradingClient.CheckSubmissionReadinessAsync(
                grpcRequest,
                deadline: deadline,
                cancellationToken: cancellationToken);

            var response = new GradingReadinessResponse(
                submission.Id,
                grpcResponse.IsReady,
                grpcResponse.Status,
                grpcResponse.Message,
                grpcResponse.CheckedAtUtc?.ToDateTime() ?? DateTime.UtcNow,
                grpcResponse.PassedChecks.ToArray(),
                grpcResponse.FailedChecks.ToArray());

            return Results.Ok(response);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled
                                      && cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Client cancelled grading readiness check for submission {SubmissionId}.",
                submissionId);

            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Client cancelled grading readiness check for submission {SubmissionId}.",
                submissionId);

            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.DeadlineExceeded)
        {
            logger.LogError(
                ex,
                "gRPC deadline exceeded while checking grading readiness for submission {SubmissionId}.",
                submissionId);

            return Results.Json(
                new
                {
                    message = "Dịch vụ kiểm tra sẵn sàng chấm bài (Grading Service) phản hồi quá thời gian cho phép.",
                    grpcStatusCode = ex.StatusCode.ToString()
                },
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Unavailable)
        {
            logger.LogError(
                ex,
                "Grading Service is unavailable while checking grading readiness for submission {SubmissionId}.",
                submissionId);

            return Results.Json(
                new
                {
                    message = "Không thể kết nối tới dịch vụ kiểm tra sẵn sàng chấm bài (Grading Service). Vui lòng thử lại sau.",
                    grpcStatusCode = ex.StatusCode.ToString()
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.InvalidArgument)
        {
            logger.LogWarning(
                ex,
                "Grading Service rejected invalid argument for submission {SubmissionId}.",
                submissionId);

            return Results.BadRequest(new
            {
                message = string.IsNullOrWhiteSpace(ex.Status.Detail)
                    ? "Dữ liệu gửi tới Grading Service không hợp lệ."
                    : ex.Status.Detail,
                grpcStatusCode = ex.StatusCode.ToString()
            });
        }
        catch (RpcException ex)
        {
            logger.LogError(
                ex,
                "gRPC error ({StatusCode}) while checking grading readiness for submission {SubmissionId}.",
                ex.StatusCode,
                submissionId);

            return Results.Json(
                new
                {
                    message = "Gọi dịch vụ kiểm tra sẵn sàng chấm bài (Grading Service) thất bại.",
                    grpcStatusCode = ex.StatusCode.ToString()
                },
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(
                ex,
                "Transport error while calling Grading Service for submission {SubmissionId}.",
                submissionId);

            return Results.Json(
                new
                {
                    message = "Không thể kết nối tới dịch vụ kiểm tra sẵn sàng chấm bài (Grading Service). Vui lòng thử lại sau."
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> GetStudentSubmissionsAsync(
        int studentId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var studentExists = await db.Students
            .AnyAsync(
                x => x.Id == studentId,
                cancellationToken);

        if (!studentExists)
        {
            return Results.NotFound(new
            {
                message = $"Không tìm thấy sinh viên có ID {studentId}."
            });
        }

        var submissions = await db.Submissions
            .AsNoTracking()
            .Where(x => x.StudentId == studentId)
            .Include(x => x.Assignment)
            .Include(x => x.Student)
            .OrderByDescending(x => x.SubmittedAt)
            .ToListAsync(cancellationToken);

        var response = submissions
            .Select(x => ToResponse(
                x,
                x.Assignment,
                x.Student))
            .ToList();

        return Results.Ok(response);
    }

    private static Dictionary<string, string[]> ValidateRequest(
        CreateSubmissionRequest request)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(request.StudentCode))
        {
            errors[nameof(request.StudentCode)] =
                ["StudentCode không được để trống."];
        }
        else if (request.StudentCode.Trim().Length > 50)
        {
            errors[nameof(request.StudentCode)] =
                ["StudentCode không được vượt quá 50 ký tự."];
        }

        if (string.IsNullOrWhiteSpace(request.RepositoryUrl))
        {
            errors[nameof(request.RepositoryUrl)] =
                ["RepositoryUrl không được để trống."];
        }
        else if (request.RepositoryUrl.Trim().Length > 2048)
        {
            errors[nameof(request.RepositoryUrl)] =
                ["RepositoryUrl không được vượt quá 2048 ký tự."];
        }
        else if (!Uri.TryCreate(
                     request.RepositoryUrl.Trim(),
                     UriKind.Absolute,
                     out var uri)
                 || (uri.Scheme != Uri.UriSchemeHttp
                     && uri.Scheme != Uri.UriSchemeHttps))
        {
            errors[nameof(request.RepositoryUrl)] =
                ["RepositoryUrl phải là URL tuyệt đối bắt đầu bằng http:// hoặc https://."];
        }

        return errors;
    }

    private static SubmissionResponse ToResponse(
        SubmissionEntity submission,
        Assignment assignment,
        Student student) => new(
            submission.Id,
            assignment.Id,
            assignment.Title,
            student.Id,
            student.StudentCode,
            submission.RepositoryUrl,
            submission.SubmittedAt,
            submission.Status.ToString(),
            submission.Score,
            submission.Feedback);
}
