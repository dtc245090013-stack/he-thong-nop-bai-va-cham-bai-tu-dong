using System.Text;
using EduSubmit.Grading.Worker.Messaging;
using EduSubmit.Messaging.Contracts;
using Xunit;

namespace EduSubmit.Grading.Worker.Tests;

public sealed class MessagingContractsAndOutboxTests
{
    [Fact]
    public void SubmissionGradingRequested_JsonRoundtrip_PreservesAllFields()
    {
        var original = new SubmissionGradingRequested
        {
            MessageId = Guid.NewGuid(),
            CorrelationId = "corr-roundtrip-123",
            SubmissionId = 105,
            AssignmentId = 2,
            StudentCode = "SV002",
            RepositoryUrl = "https://gitlab.com/team/edusubmit-hw",
            OccurredAtUtc = new DateTimeOffset(2026, 12, 18, 4, 30, 0, TimeSpan.Zero),
            SchemaVersion = SubmissionGradingRequested.CurrentSchemaVersion
        };

        var json = original.ToJson();
        var deserialized = SubmissionGradingRequested.FromUtf8Bytes(Encoding.UTF8.GetBytes(json));

        Assert.NotNull(deserialized);
        Assert.Equal(original.MessageId, deserialized.MessageId);
        Assert.Equal(original.CorrelationId, deserialized.CorrelationId);
        Assert.Equal(original.SubmissionId, deserialized.SubmissionId);
        Assert.Equal(original.AssignmentId, deserialized.AssignmentId);
        Assert.Equal(original.StudentCode, deserialized.StudentCode);
        Assert.Equal(original.RepositoryUrl, deserialized.RepositoryUrl);
        Assert.Equal(original.OccurredAtUtc, deserialized.OccurredAtUtc);
        Assert.Equal("1.0", deserialized.SchemaVersion);
    }

    [Fact]
    public void RetryHeaderParser_HandlesMultipleHeaderTypesSafely()
    {
        Assert.Equal(0, RetryHeaderParser.GetRetryCount(null));
        Assert.Equal(0, RetryHeaderParser.GetRetryCount(new Dictionary<string, object?>()));
        Assert.Equal(2, RetryHeaderParser.GetRetryCount(new Dictionary<string, object?>
        {
            [RabbitMqTopologyDefaults.RetryCountHeader] = 2
        }));
        Assert.Equal(3, RetryHeaderParser.GetRetryCount(new Dictionary<string, object?>
        {
            [RabbitMqTopologyDefaults.RetryCountHeader] = 3L
        }));
        Assert.Equal(1, RetryHeaderParser.GetRetryCount(new Dictionary<string, object?>
        {
            [RabbitMqTopologyDefaults.RetryCountHeader] = Encoding.UTF8.GetBytes("1")
        }));
        Assert.Equal(0, RetryHeaderParser.GetRetryCount(new Dictionary<string, object?>
        {
            [RabbitMqTopologyDefaults.RetryCountHeader] = -5
        }));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 16)]
    [InlineData(5, 32)]
    [InlineData(6, 60)]
    [InlineData(9, 60)]
    public void OutboxBackoffCalculator_UsesCappedExponentialBackoff(
        int attemptCount,
        int expectedDelaySeconds)
    {
        var now = new DateTimeOffset(2026, 12, 18, 5, 0, 0, TimeSpan.Zero);

        var nextAttempt = OutboxBackoffCalculator.ComputeNextAttemptAtUtc(
            now,
            attemptCount,
            maxBackoffSeconds: 60);

        Assert.Equal(now.AddSeconds(expectedDelaySeconds), nextAttempt);
    }
}
