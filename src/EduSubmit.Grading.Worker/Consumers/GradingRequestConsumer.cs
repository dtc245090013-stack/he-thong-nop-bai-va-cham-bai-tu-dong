using EduSubmit.Grading.Worker.Messaging;
using EduSubmit.Grading.Worker.Services;
using EduSubmit.Messaging.Contracts;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace EduSubmit.Grading.Worker.Consumers;

public sealed class GradingRequestConsumer(
    GradingMessageProcessor processor,
    IOptions<RabbitMqOptions> optionsAccessor,
    ILogger<GradingRequestConsumer> logger)
{
    private readonly RabbitMqOptions _options = optionsAccessor.Value;
    private readonly SemaphoreSlim _retryPublishLock = new(1, 1);

    public async Task<string> StartConsumingAsync(
        IChannel consumeChannel,
        IChannel retryPublishChannel,
        CancellationToken stoppingToken)
    {
        // PrefetchCount = 1: mỗi worker chỉ giữ tối đa 1 message chưa ACK tại một thời điểm.
        await consumeChannel.BasicQosAsync(
            prefetchSize: 0,
            prefetchCount: Math.Max((ushort)1, _options.PrefetchCount),
            global: false,
            cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(consumeChannel);

        consumer.ReceivedAsync += async (_, ea) =>
        {
            // QUAN TRỌNG (RabbitMQ.Client 7.x):
            // ea.Body là ReadOnlyMemory<byte> trỏ vào buffer tạm của frame.
            // Bắt buộc sao chép bằng .ToArray() ngay trong callback trước khi xử lý bất đồng bộ.
            var payloadCopy = ea.Body.ToArray();
            var deliveryTag = ea.DeliveryTag;
            var isRedelivered = ea.Redelivered;
            var props = ea.BasicProperties;
            var currentRetryCount = RetryHeaderParser.GetRetryCount(props?.Headers);

            try
            {
                var result = await processor.ProcessAsync(
                    payloadCopy,
                    currentRetryCount,
                    props?.MessageId,
                    props?.CorrelationId,
                    isRedelivered,
                    stoppingToken);

                switch (result.Action)
                {
                    case ProcessingAction.Ack:
                        await consumeChannel.BasicAckAsync(
                            deliveryTag: deliveryTag,
                            multiple: false,
                            cancellationToken: stoppingToken);

                        logger.LogInformation(
                            "ACKed deliveryTag={DeliveryTag} (SubmissionId={SubmissionId}, CorrelationId={CorrelationId}, MessageId={MessageId}, Outcome={Outcome}).",
                            deliveryTag,
                            result.SubmissionId,
                            result.CorrelationId,
                            result.MessageId,
                            result.Reason);
                        break;

                    case ProcessingAction.Retry:
                        await PublishToRetryQueueAsync(
                            retryPublishChannel,
                            payloadCopy,
                            props,
                            result,
                            stoppingToken);

                        // Chỉ ACK message gốc SAU KHI đã publish thành công sang retry queue (với Publisher Confirms).
                        await consumeChannel.BasicAckAsync(
                            deliveryTag: deliveryTag,
                            multiple: false,
                            cancellationToken: stoppingToken);

                        logger.LogInformation(
                            "Moved deliveryTag={DeliveryTag} to retry queue '{RetryQueue}' (NextRetry={NextRetry}/{MaxRetries}) and ACKed original message.",
                            deliveryTag,
                            _options.RetryQueueName,
                            result.NextRetryCount,
                            _options.MaxRetryAttempts);
                        break;

                    case ProcessingAction.DeadLetter:
                        // NACK với requeue=false để RabbitMQ chuyển thẳng qua DLX sang Dead Letter Queue.
                        await consumeChannel.BasicNackAsync(
                            deliveryTag: deliveryTag,
                            multiple: false,
                            requeue: false,
                            cancellationToken: stoppingToken);

                        logger.LogWarning(
                            "NACKed (requeue=false) deliveryTag={DeliveryTag} -> Dead Letter Queue '{DeadLetterQueue}' (SubmissionId={SubmissionId}, CorrelationId={CorrelationId}, MessageId={MessageId}).",
                            deliveryTag,
                            _options.DeadLetterQueueName,
                            result.SubmissionId,
                            result.CorrelationId,
                            result.MessageId);
                        break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                logger.LogInformation(
                    "Shutdown requested while handling deliveryTag={DeliveryTag}. Leaving unacknowledged for redelivery.",
                    deliveryTag);
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "Failed to finalize RabbitMQ ACK/Retry/NACK for deliveryTag={DeliveryTag}. Leaving unacknowledged for broker redelivery.",
                    deliveryTag);
            }
        };

        var consumerTag = await consumeChannel.BasicConsumeAsync(
            queue: _options.QueueName,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation(
            "Started consuming queue '{QueueName}' with manual ACK (autoAck=false, prefetchCount={PrefetchCount}, consumerTag={ConsumerTag}).",
            _options.QueueName,
            Math.Max((ushort)1, _options.PrefetchCount),
            consumerTag);

        return consumerTag;
    }

    private async Task PublishToRetryQueueAsync(
        IChannel retryPublishChannel,
        byte[] payloadCopy,
        IReadOnlyBasicProperties? originalProps,
        MessageProcessingResult result,
        CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, object?>();

        if (originalProps?.Headers is not null)
        {
            foreach (var kvp in originalProps.Headers)
            {
                headers[kvp.Key] = kvp.Value;
            }
        }

        headers[RabbitMqTopologyDefaults.RetryCountHeader] = result.NextRetryCount;
        headers[RabbitMqTopologyDefaults.LastErrorHeader] = TruncateHeader(result.Reason);

        var retryProperties = new BasicProperties
        {
            MessageId = originalProps?.MessageId ?? result.MessageId?.ToString("D"),
            CorrelationId = originalProps?.CorrelationId ?? result.CorrelationId,
            ContentType = originalProps?.ContentType ?? "application/json",
            ContentEncoding = originalProps?.ContentEncoding ?? "utf-8",
            Type = originalProps?.Type ?? SubmissionGradingRequested.MessageTypeName,
            DeliveryMode = DeliveryModes.Persistent,
            Timestamp = originalProps?.Timestamp ?? new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            Headers = headers
        };

        await _retryPublishLock.WaitAsync(cancellationToken);
        try
        {
            await retryPublishChannel.BasicPublishAsync(
                exchange: _options.RetryExchangeName,
                routingKey: _options.RetryQueueName,
                mandatory: true,
                basicProperties: retryProperties,
                body: payloadCopy,
                cancellationToken: cancellationToken);
        }
        finally
        {
            _retryPublishLock.Release();
        }
    }

    private static string TruncateHeader(string value)
    {
        const int maxLength = 500;
        return value.Length <= maxLength ? value : value[..maxLength];
    }
}
