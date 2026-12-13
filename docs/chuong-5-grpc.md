# Chương 5 – Giao tiếp giữa các dịch vụ bằng gRPC trong hệ thống EduSubmit

Tài liệu này trình bày cơ sở lý thuyết về **RPC**, **gRPC**, **Protocol Buffers** và giải thích chi tiết cách triển khai giao tiếp thực tế giữa hai dịch vụ độc lập `EduSubmit.Submission.Api` (gRPC Client) và `EduSubmit.Grading.Service` (gRPC Server) trong dự án **EduSubmit – Hệ thống nộp bài và chấm bài tự động** (nền tảng .NET 10, ASP.NET Core, Entity Framework Core và SQL Server).

> **Phạm vi Tuần 4:** Dịch vụ `EduSubmit.Grading.Service` chỉ thực hiện bước **kiểm tra mức độ sẵn sàng chấm bài** (`CheckSubmissionReadiness`) nhằm xác nhận bài nộp hợp lệ trước khi đưa vào quy trình chấm tự động. Trong phạm vi Chương 5, hệ thống **chưa chấm điểm mã nguồn**, **không trả điểm số giả** và **không thay đổi dữ liệu bài nộp trong SQL Server**.

---

## 1. RPC là gì?

**RPC** (*Remote Procedure Call* – Lời gọi thủ tục từ xa) là mô hình giao tiếp cho phép một tiến trình (**Client**) gọi trực tiếp một hàm/phương thức nằm trên một tiến trình hoặc máy chủ khác (**Server**) thông qua mạng, với cú pháp gần giống như đang gọi một hàm cục bộ trong cùng chương trình.

Cơ chế hoạt động cơ bản của RPC gồm các bước:

1. **Client** gọi phương thức trên một đối tượng đại diện (**Client Stub / Client Proxy**) do công cụ sinh tự động từ bản hợp đồng giao tiếp.
2. Client Stub đóng gói tên phương thức và các tham số thành luồng dữ liệu (**Serialization / Marshaling**) rồi gửi qua mạng tới Server.
3. **Server Stub** nhận gói tin, giải mã lại tham số (**Deserialization / Unmarshaling**) và gọi vào phần cài đặt nghiệp vụ thực tế phía Server.
4. Server xử lý xong, đóng gói giá trị trả về và gửi ngược qua mạng cho Client.
5. Client Stub giải mã phản hồi và trả đối tượng kết quả mạnh kiểu (strongly-typed) về cho mã nguồn phía Client.

Trong kiến trúc phân tán, RPC đặc biệt phù hợp khi các dịch vụ backend cần gọi nhau theo hành động rõ ràng (action-oriented) như `CheckSubmissionReadiness` thay vì luôn ép mọi thao tác về mô hình tài nguyên CRUD.

---

## 2. gRPC là gì?

**gRPC** (*gRPC Remote Procedure Calls*) là một framework RPC hiện đại, mã nguồn mở, hiệu năng cao do Google phát triển và hiện thuộc hệ sinh thái CNCF.

Các đặc điểm cốt lõi của gRPC:

- **Chạy trên HTTP/2**: Hỗ trợ ghép kênh (**multiplexing** – gửi/nhận nhiều request và response song song trên cùng một kết nối TCP), nén header (HPACK), kết nối bền vững và truyền dữ liệu nhị phân hai chiều.
- **Mặc định dùng Protocol Buffers (Protobuf)**: Dữ liệu được tuần tự hóa sang dạng **nhị phân (binary)** nhỏ gọn, tốc độ mã hóa/giải mã nhanh hơn đáng kể so với văn bản JSON.
- **Contract-first (Hợp đồng trước, mã nguồn sau)**: Giao diện dịch vụ và cấu trúc thông điệp được định nghĩa chặt chẽ trong file `.proto`, từ đó công cụ tự động sinh mã Client và Server cho nhiều ngôn ngữ (C#, Go, Java, Python, TypeScript...).
- **Hỗ trợ 4 kiểu giao tiếp**:
  1. **Unary RPC** (1 request – 1 response): kiểu đang triển khai trong EduSubmit Tuần 4 (`CheckSubmissionReadiness`).
  2. **Server Streaming RPC** (1 request – luồng nhiều response).
  3. **Client Streaming RPC** (luồng nhiều request – 1 response).
  4. **Bidirectional Streaming RPC** (luồng hai chiều đồng thời).
- **Tích hợp sẵn cơ chế phân tán**: Deadline/Timeout lan truyền, hủy yêu cầu qua `CancellationToken`, mã trạng thái chuẩn hóa (`StatusCode.Unavailable`, `StatusCode.DeadlineExceeded`, `StatusCode.InvalidArgument`, v.v.).

---

## 3. Protocol Buffers

**Protocol Buffers (Protobuf)** là cơ chế định nghĩa lược đồ dữ liệu và tuần tự hóa nhị phân độc lập với ngôn ngữ lập trình và hệ điều hành.

### 3.1. Các thành phần chính trong file `.proto`

- **`syntax = "proto3";`**: Khai báo sử dụng phiên bản cú pháp Protobuf 3.
- **`package`**: Không gian tên ở mức Protobuf (trong EduSubmit là `edusubmit.grading.v1`) để tránh xung đột tên giữa các dịch vụ và hỗ trợ quản lý phiên bản (`v1`).
- **`option csharp_namespace`**: Chỉ định namespace C# cho các lớp được sinh tự động (`EduSubmit.Grading.Contracts`).
- **`service`**: Khai báo dịch vụ gRPC gồm các phương thức RPC (`service GradingReadiness`).
- **`rpc`**: Khai báo từng phương thức gọi từ xa kèm kiểu request và kiểu response (`rpc CheckSubmissionReadiness (CheckSubmissionReadinessRequest) returns (CheckSubmissionReadinessResponse);`).
- **`message`**: Khai báo cấu trúc dữ liệu (tương tự `class` hoặc `record` trong C#), hỗ trợ kiểu vô hướng (`int32`, `string`, `bool`), danh sách (`repeated string`) và các kiểu chuẩn tích hợp sẵn (**Well-Known Types**) như `google.protobuf.Timestamp`.
- **Field number (số thứ tự trường)**: Mỗi trường trong `message` có một số nguyên duy nhất (`= 1`, `= 2`, `= 3`...). Khi truyền qua mạng, Protobuf **không gửi tên trường dạng chuỗi** như JSON mà chỉ mã hóa **field number + kiểu dây (wire type) + giá trị nhị phân**. Do đó payload nhỏ hơn nhiều và vẫn giữ tương thích ngược/xuôi miễn là không tái sử dụng hoặc đổi nghĩa field number đã phát hành.

### 3.2. Cơ chế tự động sinh mã (Code Generation)

Trong .NET, package `Grpc.Tools` tích hợp trình biên dịch `protoc` và plugin `grpc_csharp_plugin` vào quá trình `dotnet build`:

- File hợp đồng dùng chung đặt tại: `contracts/grpc/grading/v1/grading.proto`.
- Ở `EduSubmit.Grading.Service.csproj`, khai báo `GrpcServices="Server"` → chỉ sinh lớp trừu tượng phía Server (`GradingReadiness.GradingReadinessBase`) và các lớp message.
- Ở `EduSubmit.Submission.Api.csproj`, khai báo `GrpcServices="Client"` → chỉ sinh lớp gọi từ xa phía Client (`GradingReadiness.GradingReadinessClient`) và các lớp message.
- Toàn bộ mã sinh tự động nằm trong thư mục `obj/` (được bỏ qua bởi `.gitignore`), không viết tay và không commit lên Git. Việc dùng chung một file `.proto` duy nhất đảm bảo Client và Server luôn đồng bộ 100% về hợp đồng dữ liệu.

---

## 4. Cách gRPC hoạt động trong EduSubmit

Trong Tuần 4, EduSubmit bổ sung dịch vụ độc lập `EduSubmit.Grading.Service` chạy trên `http://localhost:5003` (HTTP/2-only). `EduSubmit.Submission.Api` (`http://localhost:5001`) đóng vai trò vừa là REST/GraphQL API cho client bên ngoài, vừa là **gRPC Client** gọi sang `EduSubmit.Grading.Service` (**gRPC Server**).

```text
REST Client (Browser / curl / PowerShell / REST Client)
  |
  | GET /api/submissions/{submissionId}/grading-readiness (HTTP/1.1 + JSON)
  v
EduSubmit.Submission.Api (http://localhost:5001)
  |  1. Kiểm tra submissionId > 0 (sai -> HTTP 400)
  |  2. Truy vấn SQL Server (EF Core, AsNoTracking)
  |     Không tìm thấy -> HTTP 404 (không gọi gRPC)
  |  3. Tạo CheckSubmissionReadinessRequest từ dữ liệu thật trong SQL Server
  |  4. Gọi gRPC Client (deadline 5s, truyền CancellationToken)
  |
  |  gRPC Unary RPC: GradingReadiness/CheckSubmissionReadiness
  |  HTTP/2 (h2c local) + Protocol Buffers (nhị phân)
  v
EduSubmit.Grading.Service (http://localhost:5003)
  |  5. Ghi log nhận request
  |  6. Đánh giá 5 điều kiện sẵn sàng (SubmissionReadinessEvaluator)
  |  7. Ghi nhận thời điểm UTC + danh sách passed_checks / failed_checks
  |
  |  gRPC Response (CheckSubmissionReadinessResponse - nhị phân)
  v
EduSubmit.Submission.Api
  |  8. Ánh xạ gRPC Response sang GradingReadinessResponse (JSON)
  |     Nếu Grading Service lỗi/dừng -> ghi log + trả HTTP 503/504/502
  v
REST Client nhận JSON Response (HTTP 200 OK)
```

### Lưu ý về cấu hình HTTP/2 không TLS (h2c) ở môi trường local

- gRPC bắt buộc sử dụng **HTTP/2**.
- Trên môi trường phát triển Windows local, `EduSubmit.Grading.Service` được cấu hình **Kestrel HTTP/2-only trên cleartext (`h2c`)** tại địa chỉ loopback `http://localhost:5003` (không dùng `Http1AndHttp2` trên cleartext, không mở ra mạng công cộng `0.0.0.0`).
- `EduSubmit.Submission.Api` sử dụng `SocketsHttpHandler` của .NET 10 kết nối trực tiếp bằng HTTP/2 cleartext tới `http://localhost:5003` và tái sử dụng kết nối HTTP/2 nhờ `AddGrpcClient` (`IHttpClientFactory`).
- **Cảnh báo Production:** Cấu hình `h2c` chỉ dùng cho phát triển local trên máy cá nhân. Khi triển khai môi trường production, cả Server và Client bắt buộc phải dùng **HTTPS/TLS** với chứng chỉ hợp lệ (và không được tắt xác minh chứng chỉ).

---

## 5. Giải thích chi tiết mã nguồn đã triển khai

### 5.1. Hợp đồng Protocol Buffers (`contracts/grpc/grading/v1/grading.proto`)

```protobuf
syntax = "proto3";

package edusubmit.grading.v1;

option csharp_namespace = "EduSubmit.Grading.Contracts";

import "google/protobuf/timestamp.proto";

service GradingReadiness {
  rpc CheckSubmissionReadiness (CheckSubmissionReadinessRequest) returns (CheckSubmissionReadinessResponse);
}

message CheckSubmissionReadinessRequest {
  int32 submission_id = 1;
  int32 assignment_id = 2;
  string student_code = 3;
  string repository_url = 4;
}

message CheckSubmissionReadinessResponse {
  bool is_ready = 1;
  string status = 2;
  string message = 3;
  google.protobuf.Timestamp checked_at_utc = 4;
  repeated string passed_checks = 5;
  repeated string failed_checks = 6;
}
```

- `submission_id` và `assignment_id` dùng `int32`, khớp trực tiếp với kiểu `int` của khóa chính trong EF Core (`Submission.Id`, `Assignment.Id`).
- `checked_at_utc` sử dụng kiểu chuẩn `google.protobuf.Timestamp` để biểu diễn mốc thời gian UTC chính xác, tránh sai lệch định dạng chuỗi giữa các dịch vụ.
- `passed_checks` và `failed_checks` dùng `repeated string` để truyền danh sách từng tiêu chí đạt và chưa đạt.

### 5.2. Khởi tạo gRPC Server và cấu hình Kestrel HTTP/2 (`src/EduSubmit.Grading.Service/Program.cs` & `appsettings.json`)

- Trong `appsettings.json`, Kestrel chỉ định rõ ràng giao thức `Http2` cho endpoint `http://localhost:5003`:
  ```json
  "Kestrel": {
    "EndpointDefaults": {
      "Protocols": "Http2"
    },
    "Endpoints": {
      "Grpc": {
        "Url": "http://localhost:5003",
        "Protocols": "Http2"
      }
    }
  }
  ```
  Nếu có client gửi request HTTP/1.1 tới `http://localhost:5003`, Kestrel sẽ chủ động từ chối với lỗi `400 Bad Request - An HTTP/1.x request was sent to an HTTP/2 only endpoint`, chứng minh endpoint chỉ chạy HTTP/2 đúng chuẩn.
- Trong `Program.cs`:
  - `builder.Services.AddGrpc(...)` đăng ký hạ tầng gRPC Server (`EnableDetailedErrors` chỉ bật ở Development).
  - `builder.Services.AddSingleton<SubmissionReadinessEvaluator>()` đăng ký bộ đánh giá điều kiện qua Dependency Injection.
  - `app.MapGrpcService<GradingReadinessService>()` công bố service `GradingReadiness` trên HTTP/2 pipeline.
- Dịch vụ `EduSubmit.Grading.Service` **không tham chiếu** `EduSubmit.Submission.Api` và **không kết nối SQL Server**, đảm bảo tính độc lập giữa các microservice.

### 5.3. Cài đặt nghiệp vụ gRPC Server (`Services/GradingReadinessService.cs` & `Services/SubmissionReadinessEvaluator.cs`)

- `GradingReadinessService` kế thừa `GradingReadiness.GradingReadinessBase` (lớp sinh tự động từ `grading.proto`), ghi đè phương thức `CheckSubmissionReadiness`:
  - Kiểm tra `context.CancellationToken.ThrowIfCancellationRequested()` để dừng kịp thời nếu phía client hủy yêu cầu.
  - Ghi log khi nhận request và khi hoàn tất kiểm tra.
  - Ủy quyền đánh giá cho `SubmissionReadinessEvaluator` để tách biệt logic nghiệp vụ khỏi lớp transport gRPC (dễ viết unit test độc lập).
- `SubmissionReadinessEvaluator` thực hiện đầy đủ 5 tiêu chí kiểm tra tối thiểu (không gọi ra Internet, không giới hạn cứng chỉ GitHub):
  1. `submission_id > 0`.
  2. `assignment_id > 0`.
  3. `student_code` không rỗng và không vượt quá 50 ký tự (khớp ràng buộc `Students.StudentCode`).
  4. `repository_url` không rỗng, không vượt quá 2048 ký tự và là URL tuyệt đối hợp lệ.
  5. `repository_url` sử dụng giao thức `https://` và có tên miền DNS hợp lệ, không phải địa chỉ loopback (`localhost`, `127.0.0.1`) — hỗ trợ đồng thời GitHub, GitLab, Bitbucket hoặc máy chủ Git nội bộ có tên miền hợp lệ.
- Khi cả 5 tiêu chí đạt → trả `is_ready = true`, `status = "READY"`. Khi có ít nhất 1 tiêu chí không đạt → trả `is_ready = false`, `status = "NOT_READY"` kèm danh sách `failed_checks` chi tiết.

### 5.4. Đăng ký gRPC Client bằng DI và biến môi trường (`src/EduSubmit.Submission.Api/Program.cs`)

- Địa chỉ Grading Service không hardcode trong mã nghiệp vụ mà đọc từ khóa cấu hình `Grpc:GradingServiceUrl` (có thể ghi đè qua biến môi trường `Grpc__GradingServiceUrl`):
  - `appsettings.Development.json` đặt mặc định `http://localhost:5003` cho phát triển local.
  - Nếu chạy ngoài môi trường Development mà thiếu `Grpc__GradingServiceUrl`, ứng dụng báo lỗi cấu hình rõ ràng ngay lúc khởi động.
- Đăng ký bằng `Grpc.Net.ClientFactory`:
  ```csharp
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
  ```
- Nhờ `AddGrpcClient` và `SocketsHttpHandler`, ASP.NET Core tự quản lý vòng đời kênh kết nối (`GrpcChannel`) và **tái sử dụng kết nối HTTP/2** giữa các lần gọi RPC thay vì mở socket mới mỗi request, giúp ổn định hiệu năng và tránh rò rỉ tài nguyên.

### 5.5. REST Bridge Endpoint gọi gRPC (`src/EduSubmit.Submission.Api/Endpoints/SubmissionEndpoints.cs`)

Endpoint mới: `GET /api/submissions/{submissionId:int}/grading-readiness` (được bổ sung độc lập, không làm thay đổi endpoint `POST` nộp bài và các endpoint Tuần 1–3).

Luồng xử lý trong `CheckSubmissionGradingReadinessAsync`:

1. Nếu `submissionId <= 0` → trả ngay **HTTP `400 Bad Request`** (không truy vấn DB, không gọi gRPC).
2. Truy vấn SQL Server với `AsNoTracking()` và projection chỉ lấy 4 cột cần thiết (`Id`, `AssignmentId`, `Student.StudentCode`, `RepositoryUrl`). Nếu không tồn tại → trả **HTTP `404 Not Found`** (không gọi gRPC).
3. Gọi bất đồng bộ `await gradingClient.CheckSubmissionReadinessAsync(grpcRequest, deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: cancellationToken)`.
4. Ánh xạ kết quả gRPC sang record `GradingReadinessResponse` và trả **HTTP `200 OK`** dạng JSON (không cập nhật trạng thái hay điểm số trong SQL Server).
5. Bắt và xử lý lỗi gRPC có kiểm soát kèm ghi log đầy đủ để không làm crash Submission API:
   - `StatusCode.Unavailable` hoặc `HttpRequestException` (Grading Service dừng/không kết nối được) → ghi `LogError`, trả **HTTP `503 Service Unavailable`**.
   - `StatusCode.DeadlineExceeded` (quá thời hạn 5 giây) → ghi `LogError`, trả **HTTP `504 Gateway Timeout`**.
   - `StatusCode.Cancelled` / `OperationCanceledException` khi client ngắt kết nối → ghi `LogInformation`, trả **HTTP `499 Client Closed Request`**.
   - `StatusCode.InvalidArgument` → trả **HTTP `400 Bad Request`**.
   - Các lỗi `RpcException` khác → ghi `LogError`, trả **HTTP `502 Bad Gateway`**.

---

## 6. So sánh REST API và gRPC

| Tiêu chí | REST API (HTTP/1.1 + JSON) | gRPC (HTTP/2 + Protocol Buffers) |
|---|---|---|
| **Giao thức truyền tải** | Thường dùng HTTP/1.1 (có thể chạy trên HTTP/2 nhưng không bắt buộc). | **Bắt buộc HTTP/2** (multiplexing, nén header HPACK, giữ kết nối lâu dài). |
| **Định dạng dữ liệu** | Văn bản (Text-based), phổ biến nhất là **JSON** (dễ đọc bằng mắt thường). | **Nhị phân (Binary)** bằng **Protocol Buffers** (nhỏ gọn, không đọc trực tiếp dạng text). |
| **Cách định nghĩa API** | Theo tài nguyên (URL + HTTP verb `GET/POST/PUT/DELETE`), mô tả bổ sung qua OpenAPI/Swagger (tùy chọn). | **Contract-first bắt buộc** bằng file `.proto` định nghĩa chặt chẽ `service`, `rpc`, `message` và field number. |
| **Serialization** | Mã hóa/giải mã chuỗi JSON (tốn CPU và băng thông hơn vì lặp lại tên key trong mỗi đối tượng). | Mã hóa/giải mã nhị phân dựa theo field number; kích thước payload nhỏ và tốc độ cao hơn rõ rệt. |
| **Tốc độ và hiệu suất** | Tốt cho hầu hết ứng dụng web; độ trễ cao hơn khi gọi liên tiếp khối lượng lớn giữa các dịch vụ. | **Hiệu năng rất cao**, độ trễ thấp, tiết kiệm CPU và băng thông mạng trong giao tiếp nội bộ. |
| **Khả năng streaming** | Hạn chế (chủ yếu request–response đơn lẻ; cần SSE hoặc WebSocket/SignalR riêng cho streaming). | **Hỗ trợ native 4 chế độ**: Unary, Server Streaming, Client Streaming, Bidirectional Streaming. |
| **Trình duyệt hỗ trợ** | **Hỗ trợ trực tiếp** bởi mọi trình duyệt (`fetch`, `axios`), công cụ `curl`, Postman. | Trình duyệt **không gọi trực tiếp** gRPC thuần được (cần proxy trung gian như gRPC-Web hoặc REST/GraphQL gateway). |
| **Khả năng tương thích** | Rất rộng, lỏng lẻo (loose coupling), dễ tích hợp với bên thứ ba. | Sinh code đa ngôn ngữ đồng bộ từ `.proto` (strongly-typed), chặt chẽ giữa các service nội bộ; tiến hóa schema theo quy tắc field number. |
| **Trường hợp sử dụng** | API công khai cho web/mobile/bên thứ ba, thao tác CRUD chuẩn, health check, tận dụng HTTP caching. | Giao tiếp **service-to-service** nội bộ trong kiến trúc Microservices, hệ thống cần độ trễ thấp, throughput cao hoặc streaming. |

---

## 7. Ưu điểm, hạn chế và khi nào nên sử dụng

### 7.1. Khi nào nên sử dụng REST?

- **Ưu điểm:** Quen thuộc, dễ đọc/debug bằng trình duyệt hoặc `curl`, hỗ trợ HTTP caching (`ETag`, `Cache-Control`), chuẩn mã trạng thái HTTP tường minh, tích hợp dễ dàng với mọi frontend và đối tác bên ngoài.
- **Hạn chế:** Payload JSON lớn hơn nhị phân, không có hợp đồng kiểu dữ liệu bắt buộc ở tầng biên dịch (nếu không dùng codegen OpenAPI), khó làm streaming hai chiều.
- **Nên dùng cho:** Các endpoint tiếp xúc trực tiếp với người dùng cuối hoặc bên ngoài như nộp bài (`POST /api/assignments/{id}/submissions`), tra cứu bài nộp, kiểm tra sức khỏe (`/health`).

### 7.2. Khi nào nên sử dụng gRPC?

- **Ưu điểm:** Tốc độ cao trên HTTP/2, payload nhị phân nhẹ, hợp đồng `.proto` rõ ràng giúp phát hiện sai kiểu dữ liệu ngay lúc biên dịch, hỗ trợ deadline/cancellation và streaming tốt, tái sử dụng kết nối hiệu quả.
- **Hạn chế:** Không đọc trực tiếp gói tin bằng mắt thường khi debug, trình duyệt không hỗ trợ gọi trực tiếp gRPC thuần, cần quản lý cấu hình HTTP/2 và chứng chỉ TLS cẩn thận khi triển khai.
- **Nên dùng cho:** Giao tiếp nội bộ giữa các microservice (như `EduSubmit.Submission.Api` gọi sang `EduSubmit.Grading.Service`), nơi cả hai phía cùng do hệ thống kiểm soát và cần hiệu năng, tính chặt chẽ cao.

---

## 8. Hướng dẫn chạy và kiểm thử thực tế

### 8.1. Yêu cầu môi trường

- .NET 10 SDK (`dotnet --version`).
- Docker Desktop (Linux engine) đang chạy và file `.env` có biến `MSSQL_SA_PASSWORD`.
- PowerShell 7 (`pwsh`).
- Các cổng trống: `1433` (SQL Server), `5001` (Submission API), `5003` (Grading Service), `5002` (Notification Service nếu chạy kèm kiểm thử Tuần 2).

### 8.2. Khởi động các dịch vụ theo từng cửa sổ PowerShell

**Terminal 1 – Khởi động SQL Server (tại `D:\Projects\EduSubmit`):**

```powershell
docker compose up -d sqlserver
docker compose ps
Test-NetConnection -ComputerName localhost -Port 1433
```

**Terminal 2 – Chạy Grading gRPC Service độc lập (`http://localhost:5003`, HTTP/2-only):**

```powershell
dotnet run --project .\src\EduSubmit.Grading.Service\EduSubmit.Grading.Service.csproj
```

Kết quả mong đợi:

```text
Now listening on: http://localhost:5003
Application started. Press Ctrl+C to shut down.
```

**Terminal 3 – Chạy Submission API (`http://localhost:5001`):**

```powershell
$env:ConnectionStrings__EduSubmit = "Server=localhost,1433;Database=EduSubmitDb;User Id=sa;Password=THAY_BANG_MAT_KHAU_TRONG_FILE_ENV;TrustServerCertificate=True;Encrypt=False"
$env:Grpc__GradingServiceUrl = "http://localhost:5003"
dotnet run --project .\src\EduSubmit.Submission.Api\EduSubmit.Submission.Api.csproj
```

> Lưu ý: Ở môi trường `Development`, nếu không đặt `$env:Grpc__GradingServiceUrl`, ứng dụng sẽ dùng giá trị mặc định `http://localhost:5003` trong `appsettings.Development.json`. Có thể ghi đè địa chỉ bất kỳ lúc nào bằng biến môi trường `Grpc__GradingServiceUrl`.

**Terminal 4 – Chạy kiểm thử tự động và thủ công:**

1. **Chạy bộ unit test cho Grading Service:**
   ```powershell
   dotnet test .\EduSubmit.sln
   ```
2. **Chạy smoke test gRPC thực tế (Tests A, A2, B, C, D, F):**
   ```powershell
   pwsh -NoProfile -File .\tests\GrpcSmokeTest.ps1
   ```
3. **Kiểm thử Test E (Grading Service dừng -> HTTP 503):**
   - Nhấn `Ctrl+C` ở Terminal 2 để dừng `EduSubmit.Grading.Service`.
   - Tại Terminal 4, chạy:
     ```powershell
     pwsh -NoProfile -File .\tests\GrpcSmokeTest.ps1 -ExpectGradingUnavailable -SubmissionId 1
     ```
   - Khởi động lại `EduSubmit.Grading.Service` ở Terminal 2, sau đó gọi lại:
     ```powershell
     Invoke-RestMethod -Uri "http://localhost:5001/api/submissions/1/grading-readiness" -Method Get
     ```
4. **Chạy kiểm thử hồi quy REST + GraphQL (Tuần 1 & Tuần 3):**
   ```powershell
   pwsh -NoProfile -File .\tests\GraphQLSmokeTest.ps1
   ```
5. Hoặc mở `tests/grpc-requests.http` trong VS Code (REST Client) để gửi từng request thủ công.

### 8.3. Ví dụ phản hồi JSON thực tế đã kiểm chứng

**Trường hợp hợp lệ (`GET /api/submissions/1/grading-readiness`, HTTP `200 OK`):**

```json
{
  "submissionId": 1,
  "isReady": true,
  "status": "READY",
  "message": "Bài nộp đủ điều kiện chuyển sang bước chấm.",
  "checkedAtUtc": "2026-12-13T00:14:34.7001473Z",
  "passedChecks": [
    "SubmissionId hợp lệ",
    "AssignmentId hợp lệ",
    "StudentCode hợp lệ",
    "RepositoryUrl là URL hợp lệ",
    "RepositoryUrl sử dụng HTTPS và có host hợp lệ"
  ],
  "failedChecks": []
}
```

**Trường hợp chưa đủ điều kiện (`http://` thay vì `https://`, HTTP `200 OK`):**

```json
{
  "submissionId": 1004,
  "isReady": false,
  "status": "NOT_READY",
  "message": "Bài nộp chưa đủ điều kiện chuyển sang bước chấm (1 tiêu chí chưa đạt).",
  "checkedAtUtc": "2026-12-13T00:15:46.5590512Z",
  "passedChecks": [
    "SubmissionId hợp lệ",
    "AssignmentId hợp lệ",
    "StudentCode hợp lệ",
    "RepositoryUrl là URL hợp lệ"
  ],
  "failedChecks": [
    "RepositoryUrl phải sử dụng giao thức HTTPS."
  ]
}
```

**Trường hợp `EduSubmit.Grading.Service` tạm dừng (HTTP `503 Service Unavailable`):**

```json
{
  "message": "Không thể kết nối tới dịch vụ kiểm tra sẵn sàng chấm bài (Grading Service). Vui lòng thử lại sau.",
  "grpcStatusCode": "Unavailable"
}
```

---

## 9. Kết luận

Hệ thống **EduSubmit** kết hợp nhiều giao thức giao tiếp theo đúng vai trò kiến trúc của từng tầng:

- **REST API** (Tuần 1) cho các thao tác chuẩn và cầu nối dễ tiếp cận với trình duyệt, công cụ kiểm thử và người dùng bên ngoài.
- **SignalR** (Tuần 2) cho thông báo thời gian thực từ máy chủ về giao diện sinh viên.
- **GraphQL** (Tuần 3) cho các truy vấn đọc linh hoạt, tránh over-fetching và under-fetching.
- **gRPC + Protocol Buffers** (Tuần 4) cho giao tiếp nội bộ hiệu năng cao, chặt chẽ về hợp đồng dữ liệu giữa `EduSubmit.Submission.Api` và `EduSubmit.Grading.Service`.

Sự kết hợp này giúp client bên ngoài tiếp tục gọi API qua HTTP/JSON đơn giản, trong khi các microservice phía sau vẫn hưởng trọn tốc độ của HTTP/2, tính gọn nhẹ của Protocol Buffers và khả năng phát hiện lỗi hợp đồng sớm ngay từ thời điểm biên dịch.
