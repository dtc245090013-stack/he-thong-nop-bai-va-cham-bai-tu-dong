using System.Text.Json;
using EduSubmit.Grading.Contracts;
using EduSubmit.Grading.Worker.Messaging;
using EduSubmit.Messaging.Contracts;
using Grpc.Core;
using Microsoft.Extensions.Options;

namespace EduSubmit.Grading.Worker.Services;

public sealed class GradingMessageProcessor(
    IGradingReadinessGateway gradingGateway,
    IOptions<RabbitMqOptions> optionsAccessor,
    ILogger<GradingMessageProcessor> logger)
{
    private readonly RabbitMqOptions _options = optionsAccessor.Value;

    public async Task<MessageProcessingResult> ProcessAsync(
        byte[] payloadBytes,
        int currentRetryCount,
        string? fallbackMessageId,
        string? fallbackCorrelationId,
        bool isRedelivered,
        CancellationToken cancellationToken)
    {
        SubmissionGradingRequested? message;

        try
        {
            message = SubmissionGradingRequested.FromUtf8Bytes(payloadBytes);
        }
        catch (JsonException ex)
        {
            logger.LogError(
                ex,
                "Invalid JSON payload received (HeaderMessageId={MessageId}, HeaderCorrelationId={CorrelationId}). Routing to DLQ.",
                fallbackMessageId ?? "unknown",
                fallbackCorrelationId ?? "unknown");

            return new MessageProcessingResult(
                ProcessingAction.DeadLetter,
                currentRetryCount,
                $"Payload JSON không hợp lệ: {ex.Message}");
        }

        if (message is null)
        {
            logger.LogError(
                "Null payload deserialized (HeaderMessageId={MessageId}, HeaderCorrelationId={CorrelationId}). Routing to DLQ.",
                fallbackMessageId ?? "unknown",
                fallbackCorrelationId ?? "unknown");

            return new MessageProcessingResult(
                ProcessingAction.DeadLetter,
                currentRetryCount,
                "Payload thông điệp rỗng.");
        }

        var validationError = ValidateContract(message);
        if (validationError is not null)
        {
            logger.LogError(
                "Message failed contract validation (MessageId={MessageId}, CorrelationId={CorrelationId}, SubmissionId={SubmissionId}): {Reason}. Routing to DLQ.",
                message.MessageId,
                message.CorrelationId,
                message.SubmissionId,
                validationError);

            return new MessageProcessingResult(
                ProcessingAction.DeadLetter,
                currentRetryCount,
                validationError,
                message.MessageId,
                message.CorrelationId,
                message.SubmissionId);
        }

        logger.LogInformation(
            "Processing SubmissionGradingRequested: MessageId={MessageId}, CorrelationId={CorrelationId}, SubmissionId={SubmissionId}, AssignmentId={AssignmentId}, StudentCode={StudentCode}, RetryCount={RetryCount}, Redelivered={Redelivered}.",
            message.MessageId,
            message.CorrelationId,
            message.SubmissionId,
            message.AssignmentId,
            message.StudentCode,
            currentRetryCount,
            isRedelivered);

        var grpcRequest = new CheckSubmissionReadinessRequest
        {
            SubmissionId = message.SubmissionId,
            AssignmentId = message.AssignmentId,
            StudentCode = message.StudentCode,
            RepositoryUrl = message.RepositoryUrl
        };

        try
        {
            var grpcResponse = await gradingGateway.CheckReadinessAsync(
                grpcRequest,
                cancellationToken);

            if (grpcResponse.IsReady)
            {
                logger.LogInformation(
                    "gRPC CheckSubmissionReadiness -> READY: SubmissionId={SubmissionId}, CorrelationId={CorrelationId}, MessageId={MessageId}, PassedChecks={PassedCount}, CheckedAtUtc={CheckedAtUtc:O}.",
                    message.SubmissionId,
                    message.CorrelationId,
                    message.MessageId,
                    grpcResponse.PassedChecks.Count,
                    grpcResponse.CheckedAtUtc?.ToDateTime());

                return new MessageProcessingResult(
                    ProcessingAction.Ack,
                    currentRetryCount,
                    "READY",
                    message.MessageId,
                    message.CorrelationId,
                    message.SubmissionId);
            }

            // NOT_READY là kết quả nghiệp vụ hợp lệ, KHÔNG retry.
            logger.LogWarning(
                "gRPC CheckSubmissionReadiness -> NOT_READY: SubmissionId={SubmissionId}, CorrelationId={CorrelationId}, MessageId={MessageId}, FailedChecks=[{FailedChecks}]. ACKing business result without retry.",
                message.SubmissionId,
                message.CorrelationId,
                message.MessageId,
                string.Join("; ", grpcResponse.FailedChecks));

            return new MessageProcessingResult(
                ProcessingAction.Ack,
                currentRetryCount,
                "NOT_READY",
                message.MessageId,
                message.CorrelationId,
                message.SubmissionId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Worker đang tắt dần (graceful shutdown): không ACK để RabbitMQ redeliver khi worker chạy lại.
            throw;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.InvalidArgument)
        {
            logger.LogError(
                ex,
                "gRPC rejected permanent InvalidArgument for SubmissionId={SubmissionId}, CorrelationId={CorrelationId}, MessageId={MessageId}. Routing to DLQ.",
                message.SubmissionId,
                message.CorrelationId,
                message.MessageId);

            return new MessageProcessingResult(
                ProcessingAction.DeadLetter,
                currentRetryCount,
                $"gRPC InvalidArgument: {ex.Status.Detail}",
                message.MessageId,
                message.CorrelationId,
                message.SubmissionId);
        }
        catch (RpcException ex)
        {
            return HandleTransientFailure(
                message,
                currentRetryCount,
                $"gRPC {ex.StatusCode}: {ex.Status.Detail}",
                ex);
        }
        catch (HttpRequestException ex)
        {
            return HandleTransientFailure(
                message,
                currentRetryCount,
                $"HTTP/2 transport error: {ex.Message}",
                ex);
        }
        catch (Exception ex)
        {
            return HandleTransientFailure(
                message,
                currentRetryCount,
                $"Unexpected worker processing error: {ex.Message}",
                ex);
        }
    }

    private MessageProcessingResult HandleTransientFailure(
        SubmissionGradingRequested message,
        int currentRetryCount,
        string reason,
        Exception exception)
    {
        var maxRetries = Math.Max(0, _options.MaxRetryAttempts);

        if (currentRetryCount < maxRetries)
        {
            var nextRetryCount = currentRetryCount + 1;

            logger.LogWarning(
                exception,
                "Transient failure while processing SubmissionId={SubmissionId}, CorrelationId={CorrelationId}, MessageId={MessageId}. Scheduling retry {NextRetry}/{MaxRetries} via retry queue '{RetryQueue}'. Reason: {Reason}",
                message.SubmissionId,
                message.CorrelationId,
                message.MessageId,
                nextRetryCount,
                maxRetries,
                _options.RetryQueueName,
                reason);

            return new MessageProcessingResult(
                ProcessingAction.Retry,
                nextRetryCount,
                reason,
                message.MessageId,
                message.CorrelationId,
                message.SubmissionId);
        }

        logger.LogError(
            exception,
            "Retry limit exhausted ({RetryCount}/{MaxRetries}) for SubmissionId={SubmissionId}, CorrelationId={CorrelationId}, MessageId={MessageId}. Routing to Dead Letter Queue '{DeadLetterQueue}'. Reason: {Reason}",
            currentRetryCount,
            maxRetries,
            message.SubmissionId,
            message.CorrelationId,
            message.MessageId,
            _options.DeadLetterQueueName,
            reason);

        return new MessageProcessingResult(
            ProcessingAction.DeadLetter,
            currentRetryCount,
            reason,
            message.MessageId,
            message.CorrelationId,
            message.SubmissionId);
    }

    private static string? ValidateContract(SubmissionGradingRequested message)
    {
        if (message.MessageId == Guid.Empty)
        {
            return "MessageId không được rỗng.";
        }

        if (string.IsNullOrWhiteSpace(message.CorrelationId))
        {
            return "CorrelationId không được để trống.";
        }

        if (message.SubmissionId <= 0)
        {
            return "SubmissionId phải lớn hơn 0.";
        }

        if (message.AssignmentId <= 0)
        {
            return "AssignmentId phải lớn hơn 0.";
        }

        if (string.IsNullOrWhiteSpace(message.StudentCode))
        {
            return "StudentCode không được để trống.";
        }

        if (string.IsNullOrWhiteSpace(message.RepositoryUrl))
        {
            return "RepositoryUrl không được để trống.";
        }

        return null;
    }
}
