
using Microsoft.AspNetCore.SignalR;

namespace EduSubmit.Notification.Service.Hubs;

public sealed class SubmissionHub(
    ILogger<SubmissionHub> logger) : Hub
{
    // Sinh viên tham gia nhóm nhận thông báo riêng.
    public async Task JoinStudentGroup(int studentId)
    {
        if (studentId <= 0)
        {
            throw new HubException(
                "StudentId phải là số nguyên dương.");
        }

        var groupName = GetStudentGroupName(studentId);

        await Groups.AddToGroupAsync(
            Context.ConnectionId,
            groupName);

        logger.LogInformation(
            "Connection {ConnectionId} joined group {GroupName}",
            Context.ConnectionId,
            groupName);
    }

    // Sinh viên rời khỏi nhóm thông báo.
    public async Task LeaveStudentGroup(int studentId)
    {
        if (studentId <= 0)
        {
            throw new HubException(
                "StudentId phải là số nguyên dương.");
        }

        var groupName = GetStudentGroupName(studentId);

        await Groups.RemoveFromGroupAsync(
            Context.ConnectionId,
            groupName);

        logger.LogInformation(
            "Connection {ConnectionId} left group {GroupName}",
            Context.ConnectionId,
            groupName);
    }

    // Tạo tên nhóm theo mã sinh viên.
    public static string GetStudentGroupName(int studentId)
    {
        return $"student-{studentId}";
    }
}
