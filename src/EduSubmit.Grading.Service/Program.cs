using EduSubmit.Grading.Service.Services;

var builder = WebApplication.CreateBuilder(args);

// Cấu hình Kestrel cho gRPC HTTP/2-only không TLS (h2c) trên localhost:5003
// được khai báo trong appsettings.json (Kestrel:Endpoints:Grpc).
// Lưu ý: h2c chỉ dành cho môi trường phát triển local; production cần dùng HTTPS/TLS.
builder.Services.AddGrpc(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
});

builder.Services.AddSingleton<SubmissionReadinessEvaluator>();

var app = builder.Build();

// Ánh xạ gRPC service từ hợp đồng contracts/grpc/grading/v1/grading.proto.
app.MapGrpcService<GradingReadinessService>();

// Thông báo thân thiện nếu có client HTTP/2 truy cập đường dẫn gốc.
app.MapGet("/", () =>
    "EduSubmit.Grading.Service đang chạy gRPC Server (HTTP/2). " +
    "Hãy sử dụng gRPC client (như EduSubmit.Submission.Api) để gọi RPC CheckSubmissionReadiness.");

app.Run();

// Giữ Program public để phục vụ kiểm thử tích hợp khi cần.
public partial class Program { }
