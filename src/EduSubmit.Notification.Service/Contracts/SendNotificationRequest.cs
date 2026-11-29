namespace EduSubmit.Notification.Service.Contracts;

public sealed record SendNotificationRequest(
    int SubmissionId,
    string? Status,
    string? Message
);