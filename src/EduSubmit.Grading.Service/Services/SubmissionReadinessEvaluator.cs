using EduSubmit.Grading.Contracts;
using Google.Protobuf.WellKnownTypes;

namespace EduSubmit.Grading.Service.Services;

public sealed class SubmissionReadinessEvaluator
{
    public const string ReadyStatus = "READY";
    public const string NotReadyStatus = "NOT_READY";

    private const int MaxStudentCodeLength = 50;
    private const int MaxRepositoryUrlLength = 2048;

    public CheckSubmissionReadinessResponse Evaluate(
        CheckSubmissionReadinessRequest request,
        DateTimeOffset? checkedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var passedChecks = new List<string>(capacity: 5);
        var failedChecks = new List<string>();

        // 1. Kiểm tra SubmissionId > 0.
        if (request.SubmissionId > 0)
        {
            passedChecks.Add("SubmissionId hợp lệ");
        }
        else
        {
            failedChecks.Add("SubmissionId phải lớn hơn 0.");
        }

        // 2. Kiểm tra AssignmentId > 0.
        if (request.AssignmentId > 0)
        {
            passedChecks.Add("AssignmentId hợp lệ");
        }
        else
        {
            failedChecks.Add("AssignmentId phải lớn hơn 0.");
        }

        // 3. Kiểm tra StudentCode không rỗng và phù hợp giới hạn dữ liệu EduSubmit (<= 50 ký tự).
        var trimmedStudentCode = request.StudentCode?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedStudentCode))
        {
            failedChecks.Add("StudentCode không được để trống.");
        }
        else if (trimmedStudentCode.Length > MaxStudentCodeLength)
        {
            failedChecks.Add($"StudentCode không được vượt quá {MaxStudentCodeLength} ký tự.");
        }
        else
        {
            passedChecks.Add("StudentCode hợp lệ");
        }

        // 4. Kiểm tra RepositoryUrl là URL tuyệt đối hợp lệ (<= 2048 ký tự).
        var trimmedUrl = request.RepositoryUrl?.Trim() ?? string.Empty;
        Uri? parsedUri = null;
        var isValidAbsoluteUrl = false;

        if (string.IsNullOrEmpty(trimmedUrl))
        {
            failedChecks.Add("RepositoryUrl không được để trống.");
        }
        else if (trimmedUrl.Length > MaxRepositoryUrlLength)
        {
            failedChecks.Add($"RepositoryUrl không được vượt quá {MaxRepositoryUrlLength} ký tự.");
        }
        else if (Uri.TryCreate(trimmedUrl, UriKind.Absolute, out parsedUri))
        {
            isValidAbsoluteUrl = true;
            passedChecks.Add("RepositoryUrl là URL hợp lệ");
        }
        else
        {
            failedChecks.Add("RepositoryUrl không phải là URL tuyệt đối hợp lệ.");
        }

        // 5. Kiểm tra RepositoryUrl sử dụng HTTPS và có host hợp lệ (không giới hạn duy nhất một Git provider).
        if (!isValidAbsoluteUrl || parsedUri is null)
        {
            failedChecks.Add("RepositoryUrl chưa đáp ứng yêu cầu sử dụng HTTPS và có host hợp lệ.");
        }
        else if (!string.Equals(parsedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            failedChecks.Add("RepositoryUrl phải sử dụng giao thức HTTPS.");
        }
        else if (!HasValidPublicHost(parsedUri))
        {
            failedChecks.Add("RepositoryUrl phải có tên miền (host) hợp lệ.");
        }
        else
        {
            passedChecks.Add("RepositoryUrl sử dụng HTTPS và có host hợp lệ");
        }

        var isReady = failedChecks.Count == 0;
        var timestamp = checkedAtUtc ?? DateTimeOffset.UtcNow;

        var response = new CheckSubmissionReadinessResponse
        {
            IsReady = isReady,
            Status = isReady ? ReadyStatus : NotReadyStatus,
            Message = isReady
                ? "Bài nộp đủ điều kiện chuyển sang bước chấm."
                : $"Bài nộp chưa đủ điều kiện chuyển sang bước chấm ({failedChecks.Count} tiêu chí chưa đạt).",
            CheckedAtUtc = Timestamp.FromDateTimeOffset(timestamp)
        };

        response.PassedChecks.AddRange(passedChecks);
        response.FailedChecks.AddRange(failedChecks);

        return response;
    }

    private static bool HasValidPublicHost(Uri uri)
    {
        if (string.IsNullOrWhiteSpace(uri.Host) || uri.IsLoopback)
        {
            return false;
        }

        if (uri.HostNameType != UriHostNameType.Dns)
        {
            return false;
        }

        var host = uri.Host;
        return host.Contains('.')
            && !host.StartsWith('.')
            && !host.EndsWith('.')
            && !host.Contains("..", StringComparison.Ordinal);
    }
}
