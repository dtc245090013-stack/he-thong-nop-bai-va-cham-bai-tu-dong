using EduSubmit.Grading.Contracts;

namespace EduSubmit.Grading.Worker.Services;

public sealed class GrpcGradingReadinessGateway(
    GradingReadiness.GradingReadinessClient gradingClient)
    : IGradingReadinessGateway
{
    private static readonly TimeSpan RpcTimeout = TimeSpan.FromSeconds(5);

    public async Task<CheckSubmissionReadinessResponse> CheckReadinessAsync(
        CheckSubmissionReadinessRequest request,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.Add(RpcTimeout);

        return await gradingClient.CheckSubmissionReadinessAsync(
            request,
            deadline: deadline,
            cancellationToken: cancellationToken);
    }
}
