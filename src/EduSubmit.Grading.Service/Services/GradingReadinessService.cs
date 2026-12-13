using EduSubmit.Grading.Contracts;
using Grpc.Core;

namespace EduSubmit.Grading.Service.Services;

public sealed class GradingReadinessService(
    SubmissionReadinessEvaluator evaluator,
    ILogger<GradingReadinessService> logger)
    : GradingReadiness.GradingReadinessBase
{
    public override Task<CheckSubmissionReadinessResponse> CheckSubmissionReadiness(
        CheckSubmissionReadinessRequest request,
        ServerCallContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        logger.LogInformation(
            "Received gRPC CheckSubmissionReadiness request for SubmissionId={SubmissionId}, AssignmentId={AssignmentId}, StudentCode={StudentCode}",
            request.SubmissionId,
            request.AssignmentId,
            request.StudentCode);

        var response = evaluator.Evaluate(request);

        logger.LogInformation(
            "Completed readiness check for SubmissionId={SubmissionId}: IsReady={IsReady}, Status={Status}, Passed={PassedCount}, Failed={FailedCount}",
            request.SubmissionId,
            response.IsReady,
            response.Status,
            response.PassedChecks.Count,
            response.FailedChecks.Count);

        return Task.FromResult(response);
    }
}
