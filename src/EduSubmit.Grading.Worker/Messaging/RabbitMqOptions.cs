using EduSubmit.Messaging.Contracts;

namespace EduSubmit.Grading.Worker.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMQ";

    public string HostName { get; set; } = RabbitMqTopologyDefaults.DefaultHostName;
    public int Port { get; set; } = RabbitMqTopologyDefaults.DefaultPort;
    public string VirtualHost { get; set; } = RabbitMqTopologyDefaults.DefaultVirtualHost;
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    public string ExchangeName { get; set; } = RabbitMqTopologyDefaults.DefaultExchangeName;
    public string QueueName { get; set; } = RabbitMqTopologyDefaults.DefaultQueueName;

    public string RetryExchangeName { get; set; } = RabbitMqTopologyDefaults.DefaultRetryExchangeName;
    public string RetryQueueName { get; set; } = RabbitMqTopologyDefaults.DefaultRetryQueueName;

    public string DeadLetterExchangeName { get; set; } = RabbitMqTopologyDefaults.DefaultDeadLetterExchangeName;
    public string DeadLetterQueueName { get; set; } = RabbitMqTopologyDefaults.DefaultDeadLetterQueueName;

    public int RetryDelayMilliseconds { get; set; } = RabbitMqTopologyDefaults.DefaultRetryDelayMilliseconds;
    public int MaxRetryAttempts { get; set; } = RabbitMqTopologyDefaults.DefaultMaxRetryAttempts;
    public ushort PrefetchCount { get; set; } = RabbitMqTopologyDefaults.DefaultPrefetchCount;
    public int ReconnectDelayMilliseconds { get; set; } = 3000;

    public bool IsLocalLoopbackHost()
    {
        var host = HostName?.Trim() ?? string.Empty;
        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
               || string.Equals(host, "127.0.0.1", StringComparison.Ordinal)
               || string.Equals(host, "::1", StringComparison.Ordinal);
    }
}
