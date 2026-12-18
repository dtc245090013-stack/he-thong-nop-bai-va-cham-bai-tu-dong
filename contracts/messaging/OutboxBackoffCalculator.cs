namespace EduSubmit.Messaging.Contracts;

public static class OutboxBackoffCalculator
{
    public static DateTimeOffset ComputeNextAttemptAtUtc(
        DateTimeOffset nowUtc,
        int attemptCount,
        int maxBackoffSeconds = 60)
    {
        var boundedAttempt = Math.Clamp(attemptCount, 1, 10);
        var effectiveMax = Math.Max(2, maxBackoffSeconds);
        var delaySeconds = Math.Min(effectiveMax, Math.Pow(2, boundedAttempt));
        return nowUtc.AddSeconds(delaySeconds);
    }
}
