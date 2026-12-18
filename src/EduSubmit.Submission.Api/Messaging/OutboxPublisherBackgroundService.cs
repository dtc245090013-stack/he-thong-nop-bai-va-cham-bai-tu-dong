using EduSubmit.Messaging.Contracts;
using EduSubmit.Submission.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EduSubmit.Submission.Api.Messaging;

public sealed class OutboxPublisherBackgroundService(
    IServiceScopeFactory scopeFactory,
    IRabbitMqPublisher publisher,
    OutboxSignal outboxSignal,
    IOptions<RabbitMqOptions> optionsAccessor,
    ILogger<OutboxPublisherBackgroundService> logger)
    : BackgroundService
{
    private readonly RabbitMqOptions _options = optionsAccessor.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pollingInterval = TimeSpan.FromMilliseconds(
            Math.Max(250, _options.OutboxPollingIntervalMilliseconds));

        logger.LogInformation(
            "OutboxPublisherBackgroundService started (polling every {IntervalMs} ms, batch size {BatchSize}).",
            pollingInterval.TotalMilliseconds,
            _options.OutboxBatchSize);

        // Quét ngay một lượt khi khởi động để đẩy các OutboxMessage còn tồn đọng (nếu có).
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processedCount = await ProcessPendingBatchAsync(stoppingToken);

                // Nếu vừa xử lý đủ một batch đầy, tiếp tục kiểm tra ngay lượt tiếp theo.
                if (processedCount >= _options.OutboxBatchSize)
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "Unexpected error while processing OutboxMessages batch. Will retry on next cycle.");
            }

            try
            {
                await outboxSignal.WaitAsync(pollingInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        logger.LogInformation("OutboxPublisherBackgroundService stopped gracefully.");
    }

    private async Task<int> ProcessPendingBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var now = DateTimeOffset.UtcNow;

        var pendingMessages = await db.OutboxMessages
            .Where(x => x.PublishedAtUtc == null
                        && (x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now))
            .OrderBy(x => x.Id)
            .Take(Math.Max(1, _options.OutboxBatchSize))
            .ToListAsync(cancellationToken);

        if (pendingMessages.Count == 0)
        {
            return 0;
        }

        var publishedCount = 0;

        foreach (var message in pendingMessages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await publisher.PublishOutboxMessageAsync(message, cancellationToken);

                message.PublishedAtUtc = DateTimeOffset.UtcNow;
                message.NextAttemptAtUtc = null;
                message.LastError = null;

                await db.SaveChangesAsync(cancellationToken);
                publishedCount++;

                logger.LogInformation(
                    "Published OutboxMessage Id={OutboxId}, MessageId={MessageId}, CorrelationId={CorrelationId}, Type={MessageType} to RabbitMQ queue '{QueueName}'.",
                    message.Id,
                    message.MessageId,
                    message.CorrelationId,
                    message.MessageType,
                    _options.QueueName);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failedAt = DateTimeOffset.UtcNow;
                message.AttemptCount += 1;
                message.NextAttemptAtUtc = OutboxBackoffCalculator.ComputeNextAttemptAtUtc(
                    failedAt,
                    message.AttemptCount,
                    _options.MaxBackoffSeconds);
                message.LastError = TruncateError(ex.Message);

                await db.SaveChangesAsync(cancellationToken);

                logger.LogWarning(
                    ex,
                    "Failed to publish OutboxMessage Id={OutboxId}, MessageId={MessageId}, CorrelationId={CorrelationId} (Attempt={AttemptCount}). Next retry at {NextAttemptAtUtc:O}.",
                    message.Id,
                    message.MessageId,
                    message.CorrelationId,
                    message.AttemptCount,
                    message.NextAttemptAtUtc);

                // Dừng batch hiện tại để tránh gửi dồn dập khi RabbitMQ đang gián đoạn.
                break;
            }
        }

        return publishedCount;
    }

    private static string TruncateError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return "Unknown RabbitMQ publish error.";
        }

        const int maxLength = 2000;
        return error.Length <= maxLength
            ? error
            : error[..maxLength];
    }
}
