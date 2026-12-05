using EduSubmit.Submission.Api.Data;
using EduSubmit.Submission.Api.Endpoints;
using EduSubmit.Submission.Api.GraphQL;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Đăng ký OpenAPI cho REST API.
builder.Services.AddOpenApi();

// Đọc Connection String từ biến môi trường.
var connectionString =
    builder.Configuration.GetConnectionString("EduSubmit");

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Missing connection string 'EduSubmit'. Set environment variable ConnectionStrings__EduSubmit.");
}

// Đăng ký Entity Framework Core và SQL Server.
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(connectionString));

// Đăng ký GraphQL Server (Hot Chocolate).
builder.Services
    .AddGraphQLServer()
    .AddQueryType<Query>()
    .ModifyRequestOptions(options =>
        options.IncludeExceptionDetails = builder.Environment.IsDevelopment());

// Xây dựng ứng dụng.
var app = builder.Build();

// Cấu hình OpenAPI.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Health Check.
app.MapGet("/health", () => Results.Ok(new
{
    service = "EduSubmit.Submission.Api",
    status = "Healthy",
    timestamp = DateTimeOffset.UtcNow
}));

// REST API.
app.MapAssignmentEndpoints();
app.MapSubmissionEndpoints();

// GraphQL API.
app.MapGraphQL("/graphql");

// Tự động Migration và Seed dữ liệu trong Development.
if (app.Environment.IsDevelopment())
{
    var startupLogger = app.Services
        .GetRequiredService<ILoggerFactory>()
        .CreateLogger("EduSubmit.DatabaseStartup");

    await InitializeDatabaseAsync(
        app.Services,
        startupLogger);
}

app.Run();

// Khởi tạo Database.
static async Task InitializeDatabaseAsync(
    IServiceProvider services,
    ILogger logger)
{
    const int maxAttempts = 10;

    for (var attempt = 1; attempt <= maxAttempts; attempt++)
    {
        try
        {
            await using var scope =
                services.CreateAsyncScope();

            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            await db.Database.MigrateAsync();

            await DbSeeder.SeedAsync(db);

            logger.LogInformation(
                "Database migration and sample data initialization completed.");

            return;
        }
        catch (Exception exception)
        {
            if (attempt == maxAttempts)
            {
                throw;
            }

            logger.LogWarning(
                exception,
                "Database initialization attempt {Attempt}/{MaxAttempts} failed. Retrying in 3 seconds.",
                attempt,
                maxAttempts);

            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }
}

// Giữ Program public để phục vụ kiểm thử tích hợp sau này.
public partial class Program { }
