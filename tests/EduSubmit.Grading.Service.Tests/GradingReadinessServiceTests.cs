using EduSubmit.Grading.Contracts;
using EduSubmit.Grading.Service.Services;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EduSubmit.Grading.Service.Tests;

public sealed class GradingReadinessServiceTests
{
    private readonly SubmissionReadinessEvaluator _evaluator = new();
    private readonly GradingReadinessService _service;

    public GradingReadinessServiceTests()
    {
        _service = new GradingReadinessService(
            _evaluator,
            NullLogger<GradingReadinessService>.Instance);
    }

    [Theory]
    [InlineData("https://github.com/example/student-assignment")]
    [InlineData("https://gitlab.com/team/edusubmit-lab4")]
    [InlineData("https://bitbucket.org/org/homework-04")]
    [InlineData("https://git.university.edu.vn/sv001/distributed-systems")]
    public async Task CheckSubmissionReadiness_ValidHttpsRepositories_ReturnsReady(string repositoryUrl)
    {
        var request = new CheckSubmissionReadinessRequest
        {
            SubmissionId = 1,
            AssignmentId = 2,
            StudentCode = "SV001",
            RepositoryUrl = repositoryUrl
        };

        var response = await _service.CheckSubmissionReadiness(
            request,
            new TestServerCallContext(CancellationToken.None));

        Assert.True(response.IsReady);
        Assert.Equal(SubmissionReadinessEvaluator.ReadyStatus, response.Status);
        Assert.Contains("đủ điều kiện", response.Message);
        Assert.NotNull(response.CheckedAtUtc);
        Assert.Equal(5, response.PassedChecks.Count);
        Assert.Empty(response.FailedChecks);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public async Task CheckSubmissionReadiness_InvalidSubmissionId_ReturnsNotReady(int submissionId)
    {
        var request = new CheckSubmissionReadinessRequest
        {
            SubmissionId = submissionId,
            AssignmentId = 1,
            StudentCode = "SV001",
            RepositoryUrl = "https://github.com/example/repo"
        };

        var response = await _service.CheckSubmissionReadiness(
            request,
            new TestServerCallContext(CancellationToken.None));

        Assert.False(response.IsReady);
        Assert.Equal(SubmissionReadinessEvaluator.NotReadyStatus, response.Status);
        Assert.Contains(response.FailedChecks, x => x.Contains("SubmissionId"));
        Assert.Equal(4, response.PassedChecks.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task CheckSubmissionReadiness_InvalidAssignmentId_ReturnsNotReady(int assignmentId)
    {
        var request = new CheckSubmissionReadinessRequest
        {
            SubmissionId = 1,
            AssignmentId = assignmentId,
            StudentCode = "SV001",
            RepositoryUrl = "https://github.com/example/repo"
        };

        var response = await _service.CheckSubmissionReadiness(
            request,
            new TestServerCallContext(CancellationToken.None));

        Assert.False(response.IsReady);
        Assert.Equal(SubmissionReadinessEvaluator.NotReadyStatus, response.Status);
        Assert.Contains(response.FailedChecks, x => x.Contains("AssignmentId"));
        Assert.Equal(4, response.PassedChecks.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CheckSubmissionReadiness_BlankStudentCode_ReturnsNotReady(string studentCode)
    {
        var request = new CheckSubmissionReadinessRequest
        {
            SubmissionId = 1,
            AssignmentId = 1,
            StudentCode = studentCode,
            RepositoryUrl = "https://github.com/example/repo"
        };

        var response = await _service.CheckSubmissionReadiness(
            request,
            new TestServerCallContext(CancellationToken.None));

        Assert.False(response.IsReady);
        Assert.Equal(SubmissionReadinessEvaluator.NotReadyStatus, response.Status);
        Assert.Contains(response.FailedChecks, x => x.Contains("StudentCode"));
        Assert.Equal(4, response.PassedChecks.Count);
    }

    [Fact]
    public async Task CheckSubmissionReadiness_HttpNonHttpsUrl_ReturnsNotReady()
    {
        var request = new CheckSubmissionReadinessRequest
        {
            SubmissionId = 5,
            AssignmentId = 1,
            StudentCode = "SV001",
            RepositoryUrl = "http://github.com/example/insecure-repo"
        };

        var response = await _service.CheckSubmissionReadiness(
            request,
            new TestServerCallContext(CancellationToken.None));

        Assert.False(response.IsReady);
        Assert.Equal(SubmissionReadinessEvaluator.NotReadyStatus, response.Status);
        Assert.Equal(4, response.PassedChecks.Count);
        Assert.Single(response.FailedChecks);
        Assert.Contains("HTTPS", response.FailedChecks[0]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-valid-url")]
    [InlineData("github.com/example/no-scheme")]
    public async Task CheckSubmissionReadiness_MalformedUrl_ReturnsNotReady(string repositoryUrl)
    {
        var request = new CheckSubmissionReadinessRequest
        {
            SubmissionId = 5,
            AssignmentId = 1,
            StudentCode = "SV001",
            RepositoryUrl = repositoryUrl
        };

        var response = await _service.CheckSubmissionReadiness(
            request,
            new TestServerCallContext(CancellationToken.None));

        Assert.False(response.IsReady);
        Assert.Equal(SubmissionReadinessEvaluator.NotReadyStatus, response.Status);
        Assert.Equal(3, response.PassedChecks.Count);
        Assert.Equal(2, response.FailedChecks.Count);
    }

    [Theory]
    [InlineData("https://localhost/example/repo")]
    [InlineData("https://127.0.0.1/example/repo")]
    [InlineData("https://intranet/example/repo")]
    public async Task CheckSubmissionReadiness_InvalidOrLoopbackHost_ReturnsNotReady(string repositoryUrl)
    {
        var request = new CheckSubmissionReadinessRequest
        {
            SubmissionId = 5,
            AssignmentId = 1,
            StudentCode = "SV001",
            RepositoryUrl = repositoryUrl
        };

        var response = await _service.CheckSubmissionReadiness(
            request,
            new TestServerCallContext(CancellationToken.None));

        Assert.False(response.IsReady);
        Assert.Equal(SubmissionReadinessEvaluator.NotReadyStatus, response.Status);
        Assert.Equal(4, response.PassedChecks.Count);
        Assert.Single(response.FailedChecks);
        Assert.Contains("host", response.FailedChecks[0]);
    }

    [Fact]
    public async Task CheckSubmissionReadiness_CancelledToken_ThrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var request = new CheckSubmissionReadinessRequest
        {
            SubmissionId = 1,
            AssignmentId = 1,
            StudentCode = "SV001",
            RepositoryUrl = "https://github.com/example/repo"
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            _service.CheckSubmissionReadiness(
                request,
                new TestServerCallContext(cts.Token)));
    }

    private sealed class TestServerCallContext(CancellationToken cancellationToken) : ServerCallContext
    {
        private readonly Metadata _requestHeaders = [];
        private readonly Metadata _responseTrailers = [];

        protected override string MethodCore => "/edusubmit.grading.v1.GradingReadiness/CheckSubmissionReadiness";
        protected override string HostCore => "localhost:5003";
        protected override string PeerCore => "ipv4:127.0.0.1:50000";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddSeconds(30);
        protected override Metadata RequestHeadersCore => _requestHeaders;
        protected override CancellationToken CancellationTokenCore => cancellationToken;
        protected override Metadata ResponseTrailersCore => _responseTrailers;
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new("test", []);

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) =>
            throw new NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) =>
            Task.CompletedTask;
    }
}
