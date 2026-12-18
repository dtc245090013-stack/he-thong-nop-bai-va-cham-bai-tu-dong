using RabbitMQ.Client;

namespace EduSubmit.Grading.Worker.Messaging;

public static class RabbitMqTopologyInitializer
{
    public static async Task EnsureTopologyAsync(
        IChannel channel,
        RabbitMqOptions options,
        CancellationToken cancellationToken)
    {
        // 1. Dead Letter Exchange & Dead Letter Queue (durable).
        await channel.ExchangeDeclareAsync(
            exchange: options.DeadLetterExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: options.DeadLetterQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: options.DeadLetterQueueName,
            exchange: options.DeadLetterExchangeName,
            routingKey: options.DeadLetterQueueName,
            arguments: null,
            cancellationToken: cancellationToken);

        // 2. Main Direct Exchange & Main Work Queue (durable, gắn DLX).
        await channel.ExchangeDeclareAsync(
            exchange: options.ExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        var mainQueueArguments = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = options.DeadLetterExchangeName,
            ["x-dead-letter-routing-key"] = options.DeadLetterQueueName
        };

        await channel.QueueDeclareAsync(
            queue: options.QueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: mainQueueArguments,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: options.QueueName,
            exchange: options.ExchangeName,
            routingKey: options.QueueName,
            arguments: null,
            cancellationToken: cancellationToken);

        // 3. Retry Exchange & Retry Queue với TTL -> hết hạn tự động chuyển lại Main Work Queue.
        await channel.ExchangeDeclareAsync(
            exchange: options.RetryExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        var retryQueueArguments = new Dictionary<string, object?>
        {
            ["x-message-ttl"] = options.RetryDelayMilliseconds,
            ["x-dead-letter-exchange"] = options.ExchangeName,
            ["x-dead-letter-routing-key"] = options.QueueName
        };

        await channel.QueueDeclareAsync(
            queue: options.RetryQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: retryQueueArguments,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: options.RetryQueueName,
            exchange: options.RetryExchangeName,
            routingKey: options.RetryQueueName,
            arguments: null,
            cancellationToken: cancellationToken);
    }
}
