using EduSubmit.Grading.Worker.Consumers;
using EduSubmit.Grading.Worker.Messaging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace EduSubmit.Grading.Worker;

public sealed class Worker(
    GradingRequestConsumer consumer,
    IOptions<RabbitMqOptions> optionsAccessor,
    IHostEnvironment hostEnvironment,
    ILogger<Worker> logger)
    : BackgroundService
{
    private readonly RabbitMqOptions _options = optionsAccessor.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reconnectDelay = TimeSpan.FromMilliseconds(
            Math.Max(1000, _options.ReconnectDelayMilliseconds));

        logger.LogInformation(
            "EduSubmit.Grading.Worker starting. Target RabbitMQ {HostName}:{Port} (vhost '{VirtualHost}', queue '{QueueName}').",
            _options.HostName,
            _options.Port,
            _options.VirtualHost,
            _options.QueueName);

        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? consumeChannel = null;
            IChannel? retryPublishChannel = null;
            string? consumerTag = null;

            try
            {
                var factory = CreateConnectionFactory();
                connection = await factory.CreateConnectionAsync(stoppingToken);

                consumeChannel = await connection.CreateChannelAsync(
                    options: null,
                    cancellationToken: stoppingToken);

                var retryChannelOptions = new CreateChannelOptions(
                    publisherConfirmationsEnabled: true,
                    publisherConfirmationTrackingEnabled: true);

                retryPublishChannel = await connection.CreateChannelAsync(
                    options: retryChannelOptions,
                    cancellationToken: stoppingToken);

                await RabbitMqTopologyInitializer.EnsureTopologyAsync(
                    consumeChannel,
                    _options,
                    stoppingToken);

                var disconnectedTcs = new TaskCompletionSource<string>(
                    TaskCreationOptions.RunContinuationsAsynchronously);

                connection.ConnectionShutdownAsync += (_, args) =>
                {
                    disconnectedTcs.TrySetResult($"Connection shutdown: {args.ReplyText}");
                    return Task.CompletedTask;
                };

                consumeChannel.ChannelShutdownAsync += (_, args) =>
                {
                    disconnectedTcs.TrySetResult($"Consume channel shutdown: {args.ReplyText}");
                    return Task.CompletedTask;
                };

                consumerTag = await consumer.StartConsumingAsync(
                    consumeChannel,
                    retryPublishChannel,
                    stoppingToken);

                using var cancellationRegistration = stoppingToken.Register(() =>
                    disconnectedTcs.TrySetCanceled(stoppingToken));

                var disconnectReason = await disconnectedTcs.Task;

                if (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(
                        "RabbitMQ consumer connection interrupted ({Reason}). Reconnecting in {DelaySeconds}s...",
                        disconnectReason,
                        reconnectDelay.TotalSeconds);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (InvalidOperationException ex)
            {
                // Lỗi cấu hình nghiêm trọng (ví dụ thiếu thông tin xác thực ngoài môi trường local Dev).
                logger.LogCritical(ex, "Invalid RabbitMQ configuration. Worker cannot start.");
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Unable to connect or consume from RabbitMQ ({HostName}:{Port}). Retrying in {DelaySeconds}s...",
                    _options.HostName,
                    _options.Port,
                    reconnectDelay.TotalSeconds);
            }
            finally
            {
                await CleanupResourcesAsync(
                    connection,
                    consumeChannel,
                    retryPublishChannel,
                    consumerTag);
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(reconnectDelay, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        logger.LogInformation("EduSubmit.Grading.Worker stopped gracefully.");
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
            ClientProvidedName = "EduSubmit.Grading.Worker",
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

    private async Task CleanupResourcesAsync(
        IConnection? connection,
        IChannel? consumeChannel,
        IChannel? retryPublishChannel,
        string? consumerTag)
    {
        if (consumeChannel is { IsOpen: true } && !string.IsNullOrEmpty(consumerTag))
        {
            try
            {
                await consumeChannel.BasicCancelAsync(consumerTag);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Ignored error while cancelling consumer {ConsumerTag}.", consumerTag);
            }
        }

        if (consumeChannel is not null)
        {
            try
            {
                await consumeChannel.DisposeAsync();
            }
            catch
            {
                // Bỏ qua lỗi dọn channel khi đóng kết nối.
            }
        }

        if (retryPublishChannel is not null)
        {
            try
            {
                await retryPublishChannel.DisposeAsync();
            }
            catch
            {
                // Bỏ qua lỗi dọn channel khi đóng kết nối.
            }
        }

        if (connection is not null)
        {
            try
            {
                await connection.DisposeAsync();
            }
            catch
            {
                // Bỏ qua lỗi dọn connection khi đóng kết nối.
            }
        }
    }
}
