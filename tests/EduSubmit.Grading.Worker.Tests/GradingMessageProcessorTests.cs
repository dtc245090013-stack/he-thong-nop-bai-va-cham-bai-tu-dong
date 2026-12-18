using System.Text;
using EduSubmit.Grading.Contracts;
using EduSubmit.Grading.Worker.Messaging;
using EduSubmit.Grading.Worker.Services;
using EduSubmit.Messaging.Contracts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace EduSubmit.Grading.Worker.Tests;

public sealed class GradingMessageProcessorTests
{
    private static GradingMessageProcessor CreateProcessor(
        IGradingReadinessGateway gateway,
        int maxRetryAttempts = 3)
    {
        var options = Options.Create(new RabbitMqOptions
        {
            MaxRetryAttempts = maxRetryAttempts,
            RetryQueueName = RabbitMqTopologyDefaults.DefaultRetryQueueName,
            DeadLetterQueueName = RabbitMqTopologyDefaults.DefaultDeadLetterQueueName
        });

        return new GradingMessageProcessor(
            gateway,
            options,
            NullLogger<GradingMessageProcessor>.Instance);
    }

    private static SubmissionGradingRequested CreateValidMessage(
        Guid? messageId = null,
        string? correlationId = null,
        int submissionId = 42,
        int assignmentId = 1,
        string studentCode = "SV001",
        string repositoryUrl = "https://github.com/example/edusubmit-week5") =>
        new()
        {
            MessageId = messageId ?? Guid.NewGuid(),
            CorrelationId = correlationId ?? "corr-test-001",
            SubmissionId = submissionId,
            AssignmentId = assignmentId,
            StudentCode = studentCode,
            RepositoryUrl = repositoryUrl,
            OccurredAtUtc = DateTimeOffset.UtcNow,
            SchemaVersion = SubmissionGradingRequested.CurrentSchemaVersion
        };

    [Fact]
    public async Task ProcessAsync_ValidMessageAndGrpcReady_ReturnsAck()
    {
        var gateway = new StubGradingGateway(_ =>
        {
            var response = new CheckSubmissionReadinessResponse
            {
                IsReady = true,
                Status = "READY",
                Message = "Bài nộp đủ điều kiện chuyển sang bước chấm.",
                CheckedAtUtc = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow)
            };
            response.PassedChecks.Add("SubmissionId hợp lệ");
            return Task.FromResult(response);
        });

        var processor = CreateProcessor(gateway);
        var msg = CreateValidMessage();
        var bytes = Encoding.UTF8.GetBytes(msg.ToJson());

        var result = await processor.ProcessAsync(
            bytes,
            currentRetryCount: 0,
            fallbackMessageId: msg.MessageId.ToString("D"),
            fallbackCorrelationId: msg.CorrelationId,
            isRedelivered: false,
            CancellationToken.None);

        Assert.Equal(ProcessingAction.Ack, result.Action);
        Assert.Equal("READY", result.Reason);
        Assert.Equal(msg.SubmissionId, result.SubmissionId);
        Assert.Equal(msg.CorrelationId, result.CorrelationId);
        Assert.Equal(1, gateway.CallCount);
        Assert.Equal(msg.SubmissionId, gateway.LastRequest!.SubmissionId);
        Assert.Equal(msg.AssignmentId, gateway.LastRequest.AssignmentId);
        Assert.Equal(msg.StudentCode, gateway.LastRequest.StudentCode);
        Assert.Equal(msg.RepositoryUrl, gateway.LastRequest.RepositoryUrl);
    }

    [Fact]
    public async Task ProcessAsync_ValidMessageAndGrpcNotReady_ReturnsAckWithoutRetry()
    {
        var gateway = new StubGradingGateway(_ =>
        {
            var response = new CheckSubmissionReadinessResponse
            {
                IsReady = false,
                Status = "NOT_READY",
                Message = "Bài nộp chưa đủ điều kiện.",
                CheckedAtUtc = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow)
            };
            response.FailedChecks.Add("RepositoryUrl phải sử dụng giao thức HTTPS.");
            return Task.FromResult(response);
        });

        var processor = CreateProcessor(gateway);
        var msg = CreateValidMessage(repositoryUrl: "http://github.com/example/http-only");
        var bytes = Encoding.UTF8.GetBytes(msg.ToJson());

        var result = await processor.ProcessAsync(
            bytes,
            currentRetryCount: 0,
            fallbackMessageId: msg.MessageId.ToString("D"),
            fallbackCorrelationId: msg.CorrelationId,
            isRedelivered: false,
            CancellationToken.None);

        Assert.Equal(ProcessingAction.Ack, result.Action);
        Assert.Equal("NOT_READY", result.Reason);
        Assert.Equal(1, gateway.CallCount);
    }

    [Fact]
    public async Task ProcessAsync_InvalidJsonPayload_ReturnsDeadLetterWithoutCallingGrpc()
    {
        var gateway = new StubGradingGateway(_ => throw new InvalidOperationException("Should not call gRPC"));
        var processor = CreateProcessor(gateway);
        var invalidBytes = Encoding.UTF8.GetBytes("{ not-valid-json");

        var result = await processor.ProcessAsync(
            invalidBytes,
            currentRetryCount: 0,
            fallbackMessageId: "hdr-msg-1",
            fallbackCorrelationId: "hdr-corr-1",
            isRedelivered: false,
            CancellationToken.None);

        Assert.Equal(ProcessingAction.DeadLetter, result.Action);
        Assert.Equal(0, gateway.CallCount);
    }

    [Theory]
    [InlineData(0, 1, "SV001", "https://github.com/example/repo", "corr-1")]
    [InlineData(10, 0, "SV001", "https://github.com/example/repo", "corr-1")]
    [InlineData(10, 1, "", "https://github.com/example/repo", "corr-1")]
    [InlineData(10, 1, "SV001", "", "corr-1")]
    [InlineData(10, 1, "SV001", "https://github.com/example/repo", "")]
    public async Task ProcessAsync_MissingRequiredContractFields_ReturnsDeadLetterWithoutCallingGrpc(
        int submissionId,
        int assignmentId,
        string studentCode,
        string repositoryUrl,
        string correlationId)
    {
        var gateway = new StubGradingGateway(_ => throw new InvalidOperationException("Should not call gRPC"));
        var processor = CreateProcessor(gateway);
        var msg = CreateValidMessage(
            correlationId: correlationId,
            submissionId: submissionId,
            assignmentId: assignmentId,
            studentCode: studentCode,
            repositoryUrl: repositoryUrl);

        var result = await processor.ProcessAsync(
            Encoding.UTF8.GetBytes(msg.ToJson()),
            currentRetryCount: 0,
            fallbackMessageId: null,
            fallbackCorrelationId: null,
            isRedelivered: false,
            CancellationToken.None);

        Assert.Equal(ProcessingAction.DeadLetter, result.Action);
        Assert.Equal(0, gateway.CallCount);
    }

    [Fact]
    public async Task ProcessAsync_EmptyMessageId_ReturnsDeadLetterWithoutCallingGrpc()
    {
        var gateway = new StubGradingGateway(_ => throw new InvalidOperationException("Should not call gRPC"));
        var processor = CreateProcessor(gateway);
        var msg = CreateValidMessage(messageId: Guid.Empty);

        var result = await processor.ProcessAsync(
            Encoding.UTF8.GetBytes(msg.ToJson()),
            currentRetryCount: 0,
            fallbackMessageId: null,
            fallbackCorrelationId: null,
            isRedelivered: false,
            CancellationToken.None);

        Assert.Equal(ProcessingAction.DeadLetter, result.Action);
        Assert.Equal(0, gateway.CallCount);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    public async Task ProcessAsync_TransientGrpcUnavailable_BelowMaxRetries_ReturnsRetry(
        int currentRetryCount,
        int expectedNextRetryCount)
    {
        var gateway = new StubGradingGateway(_ =>
            throw new RpcException(new Status(StatusCode.Unavailable, "Grading service stopped")));

        var processor = CreateProcessor(gateway, maxRetryAttempts: 3);
        var msg = CreateValidMessage();

        var result = await processor.ProcessAsync(
            Encoding.UTF8.GetBytes(msg.ToJson()),
            currentRetryCount: currentRetryCount,
            fallbackMessageId: msg.MessageId.ToString("D"),
            fallbackCorrelationId: msg.CorrelationId,
            isRedelivered: false,
            CancellationToken.None);

        Assert.Equal(ProcessingAction.Retry, result.Action);
        Assert.Equal(expectedNextRetryCount, result.NextRetryCount);
        Assert.Equal(1, gateway.CallCount);
    }

    [Fact]
    public async Task ProcessAsync_TransientGrpcDeadlineExceeded_BelowMaxRetries_ReturnsRetry()
    {
        var gateway = new StubGradingGateway(_ =>
            throw new RpcException(new Status(StatusCode.DeadlineExceeded, "Deadline exceeded")));

        var processor = CreateProcessor(gateway, maxRetryAttempts: 3);
        var msg = CreateValidMessage();

        var result = await processor.ProcessAsync(
            Encoding.UTF8.GetBytes(msg.ToJson()),
            currentRetryCount: 1,
            fallbackMessageId: msg.MessageId.ToString("D"),
            fallbackCorrelationId: msg.CorrelationId,
            isRedelivered: false,
            CancellationToken.None);

        Assert.Equal(ProcessingAction.Retry, result.Action);
        Assert.Equal(2, result.NextRetryCount);
    }

    [Fact]
    public async Task ProcessAsync_TransientGrpcUnavailable_WhenRetryLimitReached_ReturnsDeadLetter()
    {
        var gateway = new StubGradingGateway(_ =>
            throw new RpcException(new Status(StatusCode.Unavailable, "Still unavailable")));

        var processor = CreateProcessor(gateway, maxRetryAttempts: 3);
        var msg = CreateValidMessage();

        var result = await processor.ProcessAsync(
            Encoding.UTF8.GetBytes(msg.ToJson()),
            currentRetryCount: 3,
            fallbackMessageId: msg.MessageId.ToString("D"),
            fallbackCorrelationId: msg.CorrelationId,
            isRedelivered: false,
            CancellationToken.None);

        Assert.Equal(ProcessingAction.DeadLetter, result.Action);
        Assert.Equal(3, result.NextRetryCount);
    }

    [Fact]
    public async Task ProcessAsync_RedeliveredDuplicateMessage_ProcessesSafelyAndReturnsAck()
    {
        var gateway = new StubGradingGateway(_ => Task.FromResult(new CheckSubmissionReadinessResponse
        {
            IsReady = true,
            Status = "READY",
            Message = "OK",
            CheckedAtUtc = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow)
        }));

        var processor = CreateProcessor(gateway);
        var msg = CreateValidMessage();
        var bytes = Encoding.UTF8.GetBytes(msg.ToJson());

        var first = await processor.ProcessAsync(bytes, 0, msg.MessageId.ToString("D"), msg.CorrelationId, false, CancellationToken.None);
        var second = await processor.ProcessAsync(bytes, 0, msg.MessageId.ToString("D"), msg.CorrelationId, true, CancellationToken.None);

        Assert.Equal(ProcessingAction.Ack, first.Action);
        Assert.Equal(ProcessingAction.Ack, second.Action);
        Assert.Equal(first.MessageId, second.MessageId);
        Assert.Equal(2, gateway.CallCount);
    }

    [Fact]
    public async Task ProcessAsync_CancellationRequested_ThrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var gateway = new StubGradingGateway(_ => throw new OperationCanceledException(cts.Token));
        var processor = CreateProcessor(gateway);
        var msg = CreateValidMessage();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            processor.ProcessAsync(
                Encoding.UTF8.GetBytes(msg.ToJson()),
                currentRetryCount: 0,
                fallbackMessageId: msg.MessageId.ToString("D"),
                fallbackCorrelationId: msg.CorrelationId,
                isRedelivered: false,
                cts.Token));
    }

    private sealed class StubGradingGateway(
        Func<CheckSubmissionReadinessRequest, Task<CheckSubmissionReadinessResponse>> handler)
        : IGradingReadinessGateway
    {
        public int CallCount { get; private set; }
        public CheckSubmissionReadinessRequest? LastRequest { get; private set; }

        public Task<CheckSubmissionReadinessResponse> CheckReadinessAsync(
            CheckSubmissionReadinessRequest request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            return handler(request);
        }
    }
}
