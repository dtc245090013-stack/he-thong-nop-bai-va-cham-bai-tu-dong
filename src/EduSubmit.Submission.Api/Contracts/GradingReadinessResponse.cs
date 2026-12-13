namespace EduSubmit.Submission.Api.Contracts;

public sealed record GradingReadinessResponse(
    int SubmissionId,
    bool IsReady,
    string Status,
    string Message,
    DateTime CheckedAtUtc,
    IReadOnlyList<string> PassedChecks,
    IReadOnlyList<string> FailedChecks);
