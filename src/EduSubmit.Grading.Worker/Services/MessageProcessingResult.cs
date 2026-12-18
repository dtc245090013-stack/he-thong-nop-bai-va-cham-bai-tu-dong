namespace EduSubmit.Grading.Worker.Services;

public enum ProcessingAction
{
    Ack,
    Retry,
    DeadLetter
}

public sealed record MessageProcessingResult(
    ProcessingAction Action,
    int NextRetryCount,
    string Reason,
    Guid? MessageId = null,
    string? CorrelationId = null,
    int? SubmissionId = null);
