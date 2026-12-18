using EduSubmit.Grading.Contracts;
using EduSubmit.Grading.Worker;
using EduSubmit.Grading.Worker.Consumers;
using EduSubmit.Grading.Worker.Messaging;
using EduSubmit.Grading.Worker.Services;

var builder = Host.CreateApplicationBuilder(args);

// Cấu hình RabbitMQ từ appsettings và biến môi trường (RabbitMQ__HostName, RabbitMQ__Port, ...).
builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

// Cấu hình gRPC Client tái sử dụng Grading Service của Tuần 4 (contracts/grpc/grading/v1/grading.proto).
var gradingServiceUrl = builder.Configuration["Grpc:GradingServiceUrl"];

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

// Lưu ý: http://localhost:5003 sử dụng HTTP/2 không TLS (h2c) cho phát triển local;
// môi trường production cần dùng https:// với chứng chỉ TLS hợp lệ.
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

builder.Services.AddSingleton<IGradingReadinessGateway, GrpcGradingReadinessGateway>();
builder.Services.AddSingleton<GradingMessageProcessor>();
builder.Services.AddSingleton<GradingRequestConsumer>();
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
await host.RunAsync();
