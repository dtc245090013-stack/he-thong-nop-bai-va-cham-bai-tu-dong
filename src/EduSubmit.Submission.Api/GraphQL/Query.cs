using EduSubmit.Submission.Api.Data;
using HotChocolate;
using Microsoft.EntityFrameworkCore;

namespace EduSubmit.Submission.Api.GraphQL;

public sealed class Query
{
    // Query 1: Lấy danh sách bài tập.
    [GraphQLDescription("Lấy danh sách tất cả bài tập, sắp xếp theo ID tăng dần.")]
    public async Task<List<AssignmentGraphQl>> GetAssignmentsAsync(
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        return await db.Assignments
            .AsNoTracking()
            .OrderBy(x => x.Id)
            .Select(x => new AssignmentGraphQl(
                x.Id,
                x.Title,
                x.Description,
                x.DueDate,
                x.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    // Query 2: Lấy chi tiết một bài tập.
    [GraphQLDescription("Lấy chi tiết một bài tập theo ID. Trả về null nếu không tồn tại.")]
    public async Task<AssignmentGraphQl?> GetAssignmentByIdAsync(
        int id,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (id <= 0)
        {
            return null;
        }

        return await db.Assignments
            .AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new AssignmentGraphQl(
                x.Id,
                x.Title,
                x.Description,
                x.DueDate,
                x.CreatedAt))
            .FirstOrDefaultAsync(cancellationToken);
    }

    // Query 3: Lấy thông tin một bài nộp.
    [GraphQLDescription("Lấy chi tiết một bài nộp theo ID kèm thông tin bài tập và mã sinh viên. Trả về null nếu không tồn tại.")]
    public async Task<SubmissionGraphQl?> GetSubmissionByIdAsync(
        int id,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (id <= 0)
        {
            return null;
        }

        return await db.Submissions
            .AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new SubmissionGraphQl(
                x.Id,
                x.AssignmentId,
                x.Assignment.Title,
                x.StudentId,
                x.Student.StudentCode,
                x.RepositoryUrl,
                x.SubmittedAt,
                x.Status.ToString(),
                x.Score,
                x.Feedback))
            .FirstOrDefaultAsync(cancellationToken);
    }

    // Query 4: Lấy lịch sử nộp bài của một sinh viên.
    [GraphQLDescription("Lấy danh sách bài nộp của một sinh viên, sắp xếp theo thời gian nộp giảm dần.")]
    public async Task<List<SubmissionGraphQl>> GetStudentSubmissionsAsync(
        int studentId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (studentId <= 0)
        {
            return [];
        }

        return await db.Submissions
            .AsNoTracking()
            .Where(x => x.StudentId == studentId)
            .OrderByDescending(x => x.SubmittedAt)
            .ThenByDescending(x => x.Id)
            .Select(x => new SubmissionGraphQl(
                x.Id,
                x.AssignmentId,
                x.Assignment.Title,
                x.StudentId,
                x.Student.StudentCode,
                x.RepositoryUrl,
                x.SubmittedAt,
                x.Status.ToString(),
                x.Score,
                x.Feedback))
            .ToListAsync(cancellationToken);
    }
}

// Kiểu dữ liệu GraphQL dành cho bài tập.
[GraphQLDescription("Thông tin bài tập trong hệ thống EduSubmit.")]
public sealed record AssignmentGraphQl(
    int Id,
    string Title,
    string Description,
    DateTimeOffset DueDate,
    DateTimeOffset CreatedAt
);

// Kiểu dữ liệu GraphQL dành cho bài nộp.
[GraphQLDescription("Thông tin bài nộp của sinh viên trong hệ thống EduSubmit.")]
public sealed record SubmissionGraphQl(
    int Id,
    int AssignmentId,
    string AssignmentTitle,
    int StudentId,
    string StudentCode,
    string RepositoryUrl,
    DateTimeOffset SubmittedAt,
    string Status,
    decimal? Score,
    string? Feedback
);
