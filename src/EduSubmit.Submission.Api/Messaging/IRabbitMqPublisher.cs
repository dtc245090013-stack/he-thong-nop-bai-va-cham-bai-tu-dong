using EduSubmit.Submission.Api.Models;

namespace EduSubmit.Submission.Api.Messaging;

public interface IRabbitMqPublisher
{
    Task PublishOutboxMessageAsync(
        OutboxMessage message,
        CancellationToken cancellationToken);
}
