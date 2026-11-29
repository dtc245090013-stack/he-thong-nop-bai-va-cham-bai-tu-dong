
using EduSubmit.Notification.Service.Contracts;
using EduSubmit.Notification.Service.Hubs;
using EduSubmit.Notification.Service.Models;
using Microsoft.AspNetCore.SignalR;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSignalR();

builder.Services.AddCors(options =>
{
    options.AddPolicy("ReactClient", policy =>
    {
        policy
            .WithOrigins(
                "http://localhost:5173",
                "http://127.0.0.1:5173")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

var app = builder.Build();

app.UseCors("ReactClient");

app.MapGet("/health", () =>
{
    return Results.Ok(new
    {
        service = "EduSubmit.Notification.Service",
        status = "Healthy",
        timestamp = DateTimeOffset.UtcNow
    });
});

app.MapHub<SubmissionHub>("/hubs/submissions");

if (app.Environment.IsDevelopment())
{
    app.MapPost(
        "/api/dev/notifications/students/{studentId:int}",
        async (
            int studentId,
            SendNotificationRequest request,
            IHubContext<SubmissionHub> hubContext,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var errors = new Dictionary<string, string[]>();

            if (studentId <= 0)
            {
                errors["studentId"] =
                    ["StudentId phải là số nguyên dương."];
            }

            if (request.SubmissionId <= 0)
            {
                errors[nameof(request.SubmissionId)] =
                    ["SubmissionId phải lớn hơn 0."];
            }

            if (string.IsNullOrWhiteSpace(request.Status))
            {
                errors[nameof(request.Status)] =
                    ["Status không được để trống."];
            }

            if (string.IsNullOrWhiteSpace(request.Message))
            {
                errors[nameof(request.Message)] =
                    ["Message không được để trống."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var notification = new SubmissionNotification(
                studentId,
                request.SubmissionId,
                request.Status!.Trim(),
                request.Message!.Trim(),
                DateTimeOffset.UtcNow
            );

            var groupName =
                SubmissionHub.GetStudentGroupName(studentId);

            await hubContext.Clients
                .Group(groupName)
                .SendAsync(
                    "ReceiveNotification",
                    notification,
                    cancellationToken);

            loggerFactory
                .CreateLogger("NotificationService")
                .LogInformation(
                    "Sent notification for submission {SubmissionId} to student {StudentId}",
                    request.SubmissionId,
                    studentId);

            return Results.Ok(new
            {
                message = "Đã gửi thông báo thành công.",
                studentId,
                submissionId = request.SubmissionId
            });
        })
        .WithName("SendStudentNotification");
}

app.Run();
