using System.Text;
using EduSubmit.Messaging.Contracts;
using EduSubmit.Submission.Api.Models;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace EduSubmit.Submission.Api.Messaging;

public sealed class RabbitMqPublisher(
    IOptions<RabbitMqOptions> optionsAccessor,
    IHostEnvironment hostEnvironment,
    ILogger<RabbitMqPublisher> logger)
    : IRabbitMqPublisher, IAsyncDisposable
{
    private readonly RabbitMqOptions _options = optionsAccessor.Value;
    private readonly SemaphoreSlim _publishLock = new(1, 1);

    private IConnection? _connection;
    private IChannel? _channel;
    private bool _topologyDeclared;

    public async Task PublishOutboxMessageAsync(
        OutboxMessage message,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        await _publishLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAndTopologyDeclaredAsync(cancellationToken);

            var body = Encoding.UTF8.GetBytes(message.Payload);
            var properties = new BasicProperties
            {
                MessageId = message.MessageId.ToString("D"),
                CorrelationId = message.CorrelationId,
                ContentType = "application/json",
                ContentEncoding = "utf-8",
                Type = message.MessageType,
                DeliveryMode = DeliveryModes.Persistent,
                Timestamp = new AmqpTimestamp(message.OccurredAtUtc.ToUnixTimeSeconds()),
                Headers = new Dictionary<string, object?>
                {
                    [RabbitMqTopologyDefaults.RetryCountHeader] = 0,
                    [RabbitMqTopologyDefaults.SchemaVersionHeader] = SubmissionGradingRequested.CurrentSchemaVersion,
                    [RabbitMqTopologyDefaults.MessageTypeHeader] = message.MessageType,
                    [RabbitMqTopologyDefaults.CorrelationIdHeader] = message.CorrelationId
                }
            };

            // Publisher Confirms đã được bật trên channel:
            // lệnh await chỉ hoàn tất sau khi RabbitMQ xác nhận đã nhận và ghi bền vững message.
            await _channel!.BasicPublishAsync(
                exchange: _options.ExchangeName,
                routingKey: _options.QueueName,
                mandatory: true,
                basicProperties: properties,
                body: body,
                cancellationToken: cancellationToken);
        }
        catch (Exception)
        {
            await ResetConnectionAsync();
            throw;
        }
        finally
        {
            _publishLock.Release();
        }
    }

    private async Task EnsureConnectedAndTopologyDeclaredAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true }
            && _channel is { IsOpen: true }
            && _topologyDeclared)
        {
            return;
        }

        await ResetConnectionAsync();

        var factory = CreateConnectionFactory();
        _connection = await factory.CreateConnectionAsync(cancellationToken);

        var channelOptions = new CreateChannelOptions(
            publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);

        _channel = await _connection.CreateChannelAsync(channelOptions, cancellationToken);

        await DeclareTopologyAsync(_channel, cancellationToken);
        _topologyDeclared = true;

        logger.LogInformation(
            "Connected RabbitMQ Producer to {HostName}:{Port} (vhost '{VirtualHost}') and ensured Work Queue '{QueueName}' (Retry '{RetryQueueName}', DLQ '{DeadLetterQueueName}').",
            _options.HostName,
            _options.Port,
            _options.VirtualHost,
            _options.QueueName,
            _options.RetryQueueName,
            _options.DeadLetterQueueName);
    }

    private ConnectionFactory CreateConnectionFactory()
    {
        var hasUserName = !string.IsNullOrWhiteSpace(_options.UserName);
        var hasPassword = !string.IsNullOrWhiteSpace(_options.Password);

        if ((!hasUserName || !hasPassword)
            && !(hostEnvironment.IsDevelopment() && _options.IsLocalLoopbackHost()))
        {
            throw new InvalidOperationException(
                "Missing RabbitMQ credentials ('RabbitMQ:UserName' and 'RabbitMQ:Password'). " +
                "Set environment variables RabbitMQ__UserName and RabbitMQ__Password.");
        }

        var factory = new ConnectionFactory
        {
            HostName = _options.HostName,
            Port = _options.Port,
            VirtualHost = _options.VirtualHost,
            ClientProvidedName = "EduSubmit.Submission.Api.Producer",
            AutomaticRecoveryEnabled = true
        };

        if (hasUserName)
        {
            factory.UserName = _options.UserName;
        }

        if (hasPassword)
        {
            factory.Password = _options.Password;
        }

        return factory;
    }

    private async Task DeclareTopologyAsync(IChannel channel, CancellationToken cancellationToken)
    {
        // 1. Dead Letter Exchange & Dead Letter Queue (durable).
        await channel.ExchangeDeclareAsync(
            exchange: _options.DeadLetterExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: _options.DeadLetterQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: _options.DeadLetterQueueName,
            exchange: _options.DeadLetterExchangeName,
            routingKey: _options.DeadLetterQueueName,
            arguments: null,
            cancellationToken: cancellationToken);

        // 2. Main Direct Exchange & Main Work Queue (durable, gắn DLX).
        await channel.ExchangeDeclareAsync(
            exchange: _options.ExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        var mainQueueArguments = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = _options.DeadLetterExchangeName,
            ["x-dead-letter-routing-key"] = _options.DeadLetterQueueName
        };

        await channel.QueueDeclareAsync(
            queue: _options.QueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: mainQueueArguments,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: _options.QueueName,
            exchange: _options.ExchangeName,
            routingKey: _options.QueueName,
            arguments: null,
            cancellationToken: cancellationToken);

        // 3. Retry Exchange & Retry Queue với TTL -> hết hạn tự động quay lại Main Work Queue.
        await channel.ExchangeDeclareAsync(
            exchange: _options.RetryExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        var retryQueueArguments = new Dictionary<string, object?>
        {
            ["x-message-ttl"] = _options.RetryDelayMilliseconds,
            ["x-dead-letter-exchange"] = _options.ExchangeName,
            ["x-dead-letter-routing-key"] = _options.QueueName
        };

        await channel.QueueDeclareAsync(
            queue: _options.RetryQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: retryQueueArguments,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: _options.RetryQueueName,
            exchange: _options.RetryExchangeName,
            routingKey: _options.RetryQueueName,
            arguments: null,
            cancellationToken: cancellationToken);
    }

    private async Task ResetConnectionAsync()
    {
        _topologyDeclared = false;

        if (_channel is not null)
        {
            try
            {
                await _channel.DisposeAsync();
            }
            catch
            {
                // Bỏ qua lỗi khi dọn channel đã đứt kết nối.
            }

            _channel = null;
        }

        if (_connection is not null)
        {
            try
            {
                await _connection.DisposeAsync();
            }
            catch
            {
                // Bỏ qua lỗi khi dọn connection đã đứt kết nối.
            }

            _connection = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _publishLock.WaitAsync();
        try
        {
            await ResetConnectionAsync();
        }
        finally
        {
            _publishLock.Release();
            _publishLock.Dispose();
        }
    }
}
