namespace EduSubmit.Messaging.Contracts;

/// <summary>
/// Hằng số mặc định cho mô hình Work Queue, Retry Queue (TTL) và Dead Letter Queue (DLQ) trong EduSubmit.
/// </summary>
public static class RabbitMqTopologyDefaults
{
    public const string DefaultHostName = "localhost";
    public const int DefaultPort = 5672;
    public const string DefaultVirtualHost = "/";

    public const string DefaultExchangeName = "edusubmit.grading.direct";
    public const string DefaultQueueName = "edusubmit.grading.requests";

    public const string DefaultRetryExchangeName = "edusubmit.grading.retry.direct";
    public const string DefaultRetryQueueName = "edusubmit.grading.requests.retry";

    public const string DefaultDeadLetterExchangeName = "edusubmit.grading.dlx";
    public const string DefaultDeadLetterQueueName = "edusubmit.grading.requests.dlq";

    public const int DefaultRetryDelayMilliseconds = 3000;
    public const int DefaultMaxRetryAttempts = 3;
    public const ushort DefaultPrefetchCount = 1;

    public const string RetryCountHeader = "x-retry-count";
    public const string LastErrorHeader = "x-last-error";
    public const string SchemaVersionHeader = "x-schema-version";
    public const string MessageTypeHeader = "x-message-type";
    public const string CorrelationIdHeader = "x-correlation-id";
}
