using System.Text.Json;
using System.Text.Json.Serialization;

namespace EduSubmit.Messaging.Contracts;

/// <summary>
/// Hợp đồng thông điệp yêu cầu kiểm tra/xử lý nền cho một bài nộp (Tuần 5 - Chương 6: RabbitMQ).
/// Dùng chung giữa Producer (EduSubmit.Submission.Api) và Consumer (EduSubmit.Grading.Worker).
/// </summary>
public sealed record SubmissionGradingRequested
{
    public const string CurrentSchemaVersion = "1.0";
    public const string MessageTypeName = "edusubmit.submission.grading-requested.v1";

    public required Guid MessageId { get; init; }
    public required string CorrelationId { get; init; }
    public required int SubmissionId { get; init; }
    public required int AssignmentId { get; init; }
    public required string StudentCode { get; init; }
    public required string RepositoryUrl { get; init; }
    public required DateTimeOffset OccurredAtUtc { get; init; }
    public string SchemaVersion { get; init; } = CurrentSchemaVersion;

    public static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    public static SubmissionGradingRequested? FromUtf8Bytes(ReadOnlySpan<byte> utf8Json) =>
        JsonSerializer.Deserialize<SubmissionGradingRequested>(utf8Json, SerializerOptions);

    public static SubmissionGradingRequested? FromJson(string json) =>
        JsonSerializer.Deserialize<SubmissionGradingRequested>(json, SerializerOptions);
}
