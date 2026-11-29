
namespace EduSubmit.Notification.Service.Models;

public sealed record SubmissionNotification(
    int StudentId,
    int SubmissionId,
    string Status,
    string Message,
    DateTimeOffset SentAt
);
