using EduSubmit.Grading.Contracts;

namespace EduSubmit.Grading.Worker.Services;

public interface IGradingReadinessGateway
{
    Task<CheckSubmissionReadinessResponse> CheckReadinessAsync(
        CheckSubmissionReadinessRequest request,
        CancellationToken cancellationToken);
}
