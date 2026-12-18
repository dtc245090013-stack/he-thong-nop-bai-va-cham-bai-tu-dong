using EduSubmit.Grading.Contracts;
using EduSubmit.Submission.Api.Data;
using EduSubmit.Submission.Api.Endpoints;
using EduSubmit.Submission.Api.GraphQL;
using EduSubmit.Submission.Api.Messaging;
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

// Đọc địa chỉ Grading gRPC Service từ cấu hình (hoặc biến môi trường Grpc__GradingServiceUrl).
var gradingServiceUrl =
    builder.Configuration["Grpc:GradingServiceUrl"];

if (string.IsNullOrWhiteSpace(gradingServiceUrl))
{
    if (builder.Environment.IsDevelopment())
    {
        gradingServiceUrl = "http://localhost:5003";
    }
    else
    {
        throw new InvalidOperationException(
            "Missing gRPC setting 'Grpc:GradingServiceUrl'. Set environment variable Grpc__GradingServiceUrl.");
    }
}

if (!Uri.TryCreate(gradingServiceUrl, UriKind.Absolute, out var gradingServiceUri)
    || (gradingServiceUri.Scheme != Uri.UriSchemeHttp
        && gradingServiceUri.Scheme != Uri.UriSchemeHttps))
{
    throw new InvalidOperationException(
        $"Invalid gRPC URL '{gradingServiceUrl}' in 'Grpc:GradingServiceUrl'. Expected an absolute http:// or https:// URI.");
}

// Đăng ký gRPC Client qua Dependency Injection (tái sử dụng kết nối HTTP/2 nhờ HttpClientFactory).
// Lưu ý: Địa chỉ http://localhost:5003 sử dụng HTTP/2 không TLS (h2c) cho phát triển local;
// môi trường production cần sử dụng địa chỉ https:// với chứng chỉ TLS hợp lệ.
builder.Services
    .AddGrpcClient<GradingReadiness.GradingReadinessClient>(options =>
    {
        options.Address = gradingServiceUri;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        EnableMultipleHttp2Connections = true,
        PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
        KeepAlivePingDelay = TimeSpan.FromSeconds(60),
        KeepAlivePingTimeout = TimeSpan.FromSeconds(30)
    });

// Đăng ký cấu hình RabbitMQ Producer và Transactional Outbox BackgroundService.
// Submission API vẫn khởi động bình thường ngay cả khi RabbitMQ tạm thời chưa sẵn sàng;
// OutboxPublisherBackgroundService sẽ tự động thử lại theo exponential backoff.
builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<OutboxSignal>();
builder.Services.AddSingleton<IRabbitMqPublisher, RabbitMqPublisher>();
builder.Services.AddHostedService<OutboxPublisherBackgroundService>();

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
