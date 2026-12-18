# Chương 6 – RabbitMQ và Xử lý tác vụ nền trong hệ thống EduSubmit

Tài liệu này trình bày cơ sở lý thuyết và kiến trúc triển khai thực tế của **Message Queue**, **RabbitMQ**, **Transactional Outbox**, **Background Worker (.NET 10)**, **Retry có giới hạn** và **Dead Letter Queue (DLQ)** trong dự án **EduSubmit – Hệ thống nộp bài và chấm bài tự động**.

> **Phạm vi Tuần 5:** Khi sinh viên nộp bài qua REST API, `EduSubmit.Submission.Api` lưu đồng thời `Submission` và `OutboxMessage` vào SQL Server, phát hành bất đồng bộ thông điệp `SubmissionGradingRequested` sang **Work Queue** trên RabbitMQ để dịch vụ nền độc lập `EduSubmit.Grading.Worker` tiêu thụ và gọi lại **gRPC Grading Service** (`CheckSubmissionReadiness`) của Tuần 4. Hệ thống **chưa chấm điểm mã nguồn thật**, **không sinh điểm số giả**, **không làm thay đổi dữ liệu bài nộp** và **chưa triển khai mô hình Pub/Sub (Fanout/Topic) của Tuần 6**.

---

## 1. Message Queue là gì?

**Message Queue (Hàng đợi thông điệp)** là cơ chế giao tiếp bất đồng bộ giữa các thành phần trong hệ thống phân tán, trong đó bên gửi đặt thông điệp (message) vào một hàng đợi trung gian và bên nhận lấy ra xử lý sau theo tốc độ của riêng mình.

### Vai trò và lợi ích trong ứng dụng phân tán

- **Giảm khớp nối (Decoupling)**: `EduSubmit.Submission.Api` không cần biết có bao nhiêu tiến trình `EduSubmit.Grading.Worker` đang chạy, chạy ở đâu hay có đang tạm khởi động lại hay không.
- **Tăng tốc độ phản hồi (Asynchronous Processing)**: Khi sinh viên gọi `POST /api/assignments/{assignmentId}/submissions`, API chỉ cần lưu SQL Server (kèm bản ghi Outbox) và trả ngay `HTTP 201 Created` (~44 ms trong kiểm thử thực tế) mà không bắt trình duyệt chờ Worker xử lý xong.
- **Cân bằng tải (Load Leveling / Buffering)**: Khi hàng trăm sinh viên nộp bài sát hạn chót, hàng đợi đóng vai trò bộ đệm giúp Worker tiêu thụ đều đặn mà không làm sập hệ thống chấm bài.
- **Tăng khả năng chịu lỗi (Resilience)**: Nếu Worker tạm dừng hoặc mất kết nối, các thông điệp vẫn được lưu an toàn trong hàng đợi bền vững (durable queue) và sẽ được xử lý ngay khi Worker hoạt động trở lại.

---

## 2. RabbitMQ là gì?

**RabbitMQ** là một **Message Broker** mã nguồn mở phổ biến, cài đặt giao thức **AMQP 0-9-1** (môi trường thực tế của EduSubmit sử dụng **RabbitMQ Server 4.4.2** trên Erlang/OTP 29.2, cổng AMQP `5672` và Management UI `15672`).

Các thành phần cốt lõi trong RabbitMQ được áp dụng trực tiếp vào EduSubmit:

- **Message Broker**: Máy chủ trung gian (`localhost:5672`, virtual host `/`) chịu trách nhiệm tiếp nhận, định tuyến, lưu trữ bền vững và phân phối thông điệp.
- **Producer (Bên gửi)**: Dịch vụ `EduSubmit.Submission.Api` (thông qua `RabbitMqPublisher` sử dụng `RabbitMQ.Client 7.3.1`), gửi thông điệp `SubmissionGradingRequested` sau khi lưu bài nộp.
- **Consumer (Bên nhận)**: Dịch vụ `EduSubmit.Grading.Worker` (thông qua `GradingRequestConsumer` sử dụng `AsyncEventingBasicConsumer`), nhận thông điệp từ hàng đợi và gọi gRPC kiểm tra sẵn sàng.
- **Exchange (Bộ định tuyến)**: Thành phần nhận thông điệp từ Producer và định tuyến tới Queue theo quy tắc. Trong Tuần 5, EduSubmit dùng **Direct Exchange** (mô hình Point-to-Point / Work Queue):
  - Exchange chính: `edusubmit.grading.direct`
  - Exchange retry: `edusubmit.grading.retry.direct`
  - Dead Letter Exchange (DLX): `edusubmit.grading.dlx`
- **Queue (Hàng đợi)**: Nơi lưu trữ thông điệp chờ Consumer xử lý:
  - Queue chính: `edusubmit.grading.requests`
  - Retry Queue (TTL 3000 ms): `edusubmit.grading.requests.retry`
  - Dead Letter Queue (DLQ): `edusubmit.grading.requests.dlq`
- **Routing Key & Binding**: Khóa định tuyến nối Exchange với Queue (ví dụ exchange `edusubmit.grading.direct` gắn kết tới queue `edusubmit.grading.requests` qua routing key `edusubmit.grading.requests`).

---

## 3. Work Queue (Hàng đợi công việc)

**Work Queue** (còn gọi là *Task Queue* / *Competing Consumers*) là mô hình **Point-to-Point** trong đó mỗi tác vụ được đưa vào một hàng đợi duy nhất (`edusubmit.grading.requests`) và được phân phối cho **một** worker xử lý (khác với Pub/Sub khi một sự kiện được nhân bản cho nhiều subscriber khác nhau).

Trong EduSubmit:

1. `OutboxPublisherBackgroundService` trong `EduSubmit.Submission.Api` đọc từng thông điệp chưa phát hành từ SQL Server và gửi vào `edusubmit.grading.direct` → `edusubmit.grading.requests`.
2. `EduSubmit.Grading.Worker` cấu hình `BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false)` — nghĩa là RabbitMQ chỉ giao tối đa **1 thông điệp chưa xác nhận (unacked)** tại một thời điểm cho mỗi worker. Khi cần mở rộng quy mô, có thể chạy song song nhiều bản sao `EduSubmit.Grading.Worker` và RabbitMQ sẽ chia đều việc theo nguyên tắc **fair dispatch** (worker nào rảnh và ACK trước sẽ nhận tiếp).

---

## 4. Background Worker trong .NET

Trong .NET 10, tác vụ chạy nền dài hạn được xây dựng bằng template `dotnet new worker` (**Worker Service**, gói `Microsoft.Extensions.Hosting`), hoạt động như một tiến trình độc lập không cần mở cổng HTTP.

Các thành phần được sử dụng trong `src/EduSubmit.Grading.Worker` và `src/EduSubmit.Submission.Api`:

- **Hosted Service (`IHostedService`) & `BackgroundService`**: Lớp cơ sở giúp viết vòng lặp chạy nền thông qua phương thức `ExecuteAsync(CancellationToken stoppingToken)`.
  - Trong `EduSubmit.Grading.Worker/Worker.cs`: duy trì kết nối RabbitMQ, khởi tạo topology bền vững, đăng ký consumer và tự động kết nối lại nếu broker tạm thời gián đoạn.
  - Trong `EduSubmit.Submission.Api/Messaging/OutboxPublisherBackgroundService.cs`: quét bảng `OutboxMessages` và phát hành thông điệp sang RabbitMQ độc lập với luồng HTTP request.
- **Dependency Injection (DI)**: Toàn bộ tùy chọn cấu hình (`IOptions<RabbitMqOptions>`), gRPC client (`GradingReadiness.GradingReadinessClient` qua `AddGrpcClient`), `IGradingReadinessGateway`, `GradingMessageProcessor`, `GradingRequestConsumer` và `ILogger<T>` đều được quản lý qua DI container trong `Program.cs`.
- **`CancellationToken` & Graceful Shutdown**: Khi nhấn `Ctrl+C` hoặc hệ điều hành yêu cầu dừng service, `stoppingToken` được kích hoạt; Worker hủy đăng ký consumer (`BasicCancelAsync`), dừng nhận thêm message mới, không ACK message đang xử lý dở (để RabbitMQ giao lại khi Worker chạy lại) rồi đóng channel và connection an toàn.

---

## 5. Message Acknowledgement, Prefetch và Bộ nhớ RabbitMQ.Client 7.x

### 5.1. Cơ chế ACK, NACK và Redelivery

- **Auto ACK (`autoAck: true`)**: RabbitMQ xóa message ngay khi vừa gửi xuống mạng mà không biết Worker xử lý thành công hay bị crash giữa chừng → **không dùng** cho tác vụ có xử lý nghiệp vụ vì dễ mất dữ liệu.
- **Manual ACK (`autoAck: false`)**: Được cấu hình bắt buộc trong `GradingRequestConsumer.StartConsumingAsync`. Worker chỉ gọi `await consumeChannel.BasicAckAsync(deliveryTag, multiple: false, ...)` **sau khi** đã gọi xong gRPC `CheckSubmissionReadiness` (kết quả `READY` hoặc `NOT_READY`) hoặc **sau khi** đã publish sang Retry Queue và nhận xác nhận thành công.
- **Manual NACK (`BasicNackAsync(..., requeue: false)`)**: Khi thông điệp sai định dạng JSON/thiếu trường bắt buộc hoặc đã vượt quá giới hạn 3 lần retry, Worker từ chối message với `requeue: false` để RabbitMQ định tuyến ngay qua Dead Letter Exchange sang `edusubmit.grading.requests.dlq` thay vì đẩy ngược lại đầu hàng đợi gây lặp vô hạn.
- **Redelivery & At-least-once delivery**: Nếu Worker bị dừng đột ngột trước khi kịp gửi ACK, RabbitMQ tự động đưa thông điệp trở lại trạng thái `Ready` và giao lại (cờ `ea.Redelivered = true`). Do đó mô hình Work Queue đảm bảo ngữ nghĩa **at-least-once** (ít nhất một lần), **không phải** *exactly-once*.
- **Tính an toàn khi nhận trùng (Idempotency)**: Mỗi thông điệp mang `MessageId` (`Guid`) và `CorrelationId` duy nhất. Vì tác vụ Tuần 5 chỉ gọi RPC đọc `CheckSubmissionReadiness` (không cộng/trừ điểm, không sửa trạng thái bài nộp trong SQL Server), việc nhận lại cùng một thông điệp khi redelivery hoàn toàn an toàn và không làm sai lệch dữ liệu.

### 5.2. Prefetch và Lưu ý bộ nhớ trong `RabbitMQ.Client 7.3.1`

- **Prefetch (`BasicQosAsync` với `prefetchCount: 1`)**: Giới hạn mỗi Consumer chỉ giữ tối đa 1 thông điệp chưa ACK tại một thời điểm, tránh việc một worker gom hết hàng đợi vào RAM rồi treo hoặc làm rò rỉ chỉ số `messages_unacknowledged`.
- **An toàn vùng nhớ `ea.Body`**: Trong `RabbitMQ.Client 7.x`, `ea.Body` có kiểu `ReadOnlyMemory<byte>` trỏ tới bộ đệm tạm của frame AMQP. Trong `GradingRequestConsumer.cs`, toàn bộ payload được sao chép ngay đầu callback bằng `var payloadCopy = ea.Body.ToArray();` trước khi thực hiện bất kỳ thao tác `await` nào.
- **An toàn đa luồng trên Channel**: `RabbitMQ.Client` không cho phép nhiều luồng đồng thời cùng gọi `BasicPublishAsync` trên một `IChannel`. Cả `RabbitMqPublisher` (Producer) và `GradingRequestConsumer` (Retry Publisher) đều dùng `SemaphoreSlim(1, 1)` để tuần tự hóa truy cập channel và tách riêng `consumeChannel` với `retryPublishChannel`.

---

## 6. Độ bền vững thông điệp (Message Durability & Publisher Confirms)

Để giảm tối đa nguy cơ mất thông điệp khi RabbitMQ khởi động lại hoặc gặp sự cố mạng, EduSubmit áp dụng đồng bộ 3 lớp bảo vệ:

1. **Durable Queue & Exchange (`durable: true`)**: Cả 3 exchange (`edusubmit.grading.direct`, `edusubmit.grading.retry.direct`, `edusubmit.grading.dlx`) và 3 queue (`edusubmit.grading.requests`, `edusubmit.grading.requests.retry`, `edusubmit.grading.requests.dlq`) đều khai báo `durable: true` để định nghĩa hàng đợi tồn tại qua các lần khởi động lại broker.
2. **Persistent Message (`DeliveryMode = DeliveryModes.Persistent`)**: Mọi message gửi từ `RabbitMqPublisher` và khi chuyển tiếp sang Retry Queue đều được đánh dấu lưu bền vững xuống đĩa của RabbitMQ.
3. **Publisher Confirms**: Kênh gửi tin được mở bằng `new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true)` cùng `mandatory: true`. Trong `RabbitMQ.Client 7.x`, lệnh `await channel.BasicPublishAsync(...)` chỉ hoàn tất khi RabbitMQ gửi lại xác nhận đã tiếp nhận thành công; nếu broker không xác nhận hoặc mất kết nối, lệnh ném ngoại lệ để tầng Outbox giữ lại bản ghi và thử lại sau.

---

## 7. Retry có giới hạn và Dead Letter Queue (DLQ)

Trong hệ thống phân tán, lỗi được phân làm hai nhóm và xử lý khác nhau trong `GradingMessageProcessor.cs`:

| Loại tình huống | Ví dụ trong EduSubmit | Cách xử lý |
|---|---|---|
| **Kết quả nghiệp vụ hợp lệ** | gRPC trả `READY` hoặc `NOT_READY` (ví dụ repo dùng `http://` thay vì `https://`) | Ghi log rõ ràng và **ACK ngay**, **không retry**, **không đưa vào DLQ**. |
| **Lỗi dữ liệu vĩnh viễn** | JSON hỏng, thiếu `MessageId` / `CorrelationId` / `StudentCode` / `RepositoryUrl`, `SubmissionId <= 0`, hoặc gRPC `InvalidArgument` | Ghi log lỗi và **`BasicNackAsync(requeue: false)`** → đi thẳng vào **DLQ** (`edusubmit.grading.requests.dlq`), không gọi gRPC lãng phí. |
| **Lỗi hệ thống tạm thời** | `EduSubmit.Grading.Service` tạm dừng (`RpcException: Unavailable`), quá thời hạn (`DeadlineExceeded`), lỗi mạng HTTP/2 | Nếu `x-retry-count < 3`: publish bản sao bền vững kèm `x-retry-count + 1` sang **Retry Queue** (`edusubmit.grading.requests.retry`, TTL 3000 ms), **chờ Publisher Confirm thành công rồi mới ACK bản gốc**. Khi hết TTL, RabbitMQ tự đẩy message quay lại `edusubmit.grading.requests`.<br>Nếu `x-retry-count >= 3`: ghi log hết lượt retry và **`BasicNackAsync(requeue: false)`** → chuyển sang **DLQ** (`edusubmit.grading.requests.dlq`). |

Cơ chế **Retry Queue (TTL) + giới hạn 3 lần + DLQ** giải quyết triệt để vấn đề **poison message** (thông điệp độc hại lặp vô hạn làm nghẽn toàn bộ Worker), đồng thời vẫn lưu giữ nguyên vẹn payload và metadata (`x-retry-count`, `x-last-error`, `x-death`) trong DLQ để kỹ sư kiểm tra hoặc xử lý lại sau.

---

## 8. Transactional Outbox Pattern

### 8.1. Vấn đề Dual-Write

Nếu trong endpoint `POST /api/assignments/{assignmentId}/submissions`, API lưu `Submission` vào SQL Server xong rồi gọi thẳng `RabbitMQ.BasicPublishAsync`:

- Nếu RabbitMQ đang tắt hoặc đứt mạng giữa chừng, bài nộp **đã được lưu trong SQL Server** nhưng thông điệp **không bao giờ tới được RabbitMQ** → mất yêu cầu xử lý nền.
- Ngược lại, nếu gọi RabbitMQ trước rồi lưu SQL Server thất bại, Worker lại nhận được một `SubmissionId` không tồn tại.

Đây là bài toán kinh điển **Dual-Write** trong hệ thống phân tán.

### 8.2. Cách EduSubmit giải quyết bằng Transactional Outbox

1. **Bảng `OutboxMessages`** (entity `Models/OutboxMessage.cs`, migration `AddOutboxMessages`): lưu `Id`, `MessageId` (unique), `MessageType`, `Payload` (JSON của `SubmissionGradingRequested`), `OccurredAtUtc`, `PublishedAtUtc`, `AttemptCount`, `NextAttemptAtUtc`, `LastError`, `CorrelationId` kèm chỉ mục `(PublishedAtUtc, NextAttemptAtUtc, Id)`.
2. **Ghi nguyên tử trong cùng 1 SQL Transaction** (`Endpoints/SubmissionEndpoints.cs`):
   ```csharp
   await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
   db.Submissions.Add(submission);
   await db.SaveChangesAsync(cancellationToken); // lấy Submission.Id thật từ SQL Server

   // Tạo SubmissionGradingRequested & OutboxMessage chứa đúng Submission.Id
   db.OutboxMessages.Add(outboxMessage);
   await db.SaveChangesAsync(cancellationToken);
   await transaction.CommitAsync(cancellationToken);

   outboxSignal.NotifyNewMessage(); // đánh thức OutboxPublisherBackgroundService không chặn HTTP
   ```
3. **Phát hành nền kèm Exponential Backoff** (`Messaging/OutboxPublisherBackgroundService.cs` & `OutboxBackoffCalculator.cs`):
   - Khi RabbitMQ hoạt động bình thường: gửi message qua `RabbitMqPublisher` (có Publisher Confirms) rồi mới cập nhật `PublishedAtUtc = DateTimeOffset.UtcNow`.
   - Khi RabbitMQ tạm thời gián đoạn: `EduSubmit.Submission.Api` **vẫn khởi động và nhận bài nộp bình thường**; Outbox tăng `AttemptCount`, ghi `LastError` và hẹn `NextAttemptAtUtc` theo lũy thừa `2s → 4s → 8s → 16s → 32s → tối đa 60s` để không quét dồn dập. Ngay khi RabbitMQ khả dụng trở lại, các bản ghi tồn đọng tự động được phát hành và đánh dấu `PublishedAtUtc`.

---

## 9. Kiến trúc EduSubmit sau Tuần 5

```text
REST Client (Browser / PowerShell / REST Client)
  |
  | POST /api/assignments/{assignmentId}/submissions (HTTP/1.1 + JSON)
  v
EduSubmit.Submission.Api (http://localhost:5001) [REST + GraphQL + gRPC Client + RabbitMQ Producer]
  |  1. Validate & lưu Submission + OutboxMessage trong 1 SQL Server Transaction
  |  2. Trả ngay HTTP 201 Created (+ header X-Correlation-Id) -> KHÔNG chờ Worker
  |
  v
SQL Server (localhost:1433 - EduSubmitDb: Students, Assignments, Submissions, OutboxMessages)
  ^
  |  3. OutboxPublisherBackgroundService đọc bản ghi chưa publish
  |     Gửi sang RabbitMQ với Publisher Confirms + Persistent Message
  |     (Lỗi broker -> giữ Outbox + exponential backoff 2s..60s)
  v
RabbitMQ Broker (localhost:5672 | Management UI: http://localhost:15672)
  |-- Exchange: edusubmit.grading.direct        -> Queue: edusubmit.grading.requests (durable)
  |-- Exchange: edusubmit.grading.retry.direct  -> Queue: edusubmit.grading.requests.retry (durable, TTL 3000ms -> quay lại main)
  |-- Exchange: edusubmit.grading.dlx           -> Queue: edusubmit.grading.requests.dlq (durable)
  |
  |  4. AsyncEventingBasicConsumer (autoAck=false, prefetchCount=1, copy ea.Body.ToArray())
  v
EduSubmit.Grading.Worker (.NET 10 Worker Service - chạy độc lập)
  |  5. Deserialize & validate SubmissionGradingRequested
  |  6. Gọi Unary RPC CheckSubmissionReadiness (HTTP/2 + Protocol Buffers, deadline 5s)
  |
  v
EduSubmit.Grading.Service (http://localhost:5003, HTTP/2-only gRPC Server - Tuần 4)
  |  7. Đánh giá 5 điều kiện sẵn sàng -> trả READY hoặc NOT_READY
  v
EduSubmit.Grading.Worker
  |  8. READY / NOT_READY  -> Manual ACK
  |     Lỗi gRPC tạm thời  -> Retry Queue (tối đa 3 lần, ACK sau khi publish retry confirmed)
  |     Hết 3 lần / JSON lỗi -> BasicNackAsync(requeue=false) -> Dead Letter Queue
```

### Cấu trúc mã nguồn Tuần 5

- **Hợp đồng dùng chung (`contracts/messaging/`)**:
  - `EduSubmit.Messaging.Contracts.csproj`: thư viện .NET 10 độc lập, không vòng phụ thuộc.
  - `SubmissionGradingRequested.cs`: bản ghi hợp đồng chứa `MessageId`, `CorrelationId`, `SubmissionId`, `AssignmentId`, `StudentCode`, `RepositoryUrl`, `OccurredAtUtc`, `SchemaVersion` (`"1.0"`).
  - `RabbitMqTopologyDefaults.cs` & `OutboxBackoffCalculator.cs`: hằng số queue/exchange/header và hàm tính exponential backoff dùng chung.
- **Producer & Transactional Outbox (`src/EduSubmit.Submission.Api/`)**:
  - `Models/OutboxMessage.cs`, `Data/AppDbContext.cs`, `Migrations/*_AddOutboxMessages.cs`.
  - `Messaging/RabbitMqOptions.cs`, `Messaging/IRabbitMqPublisher.cs`, `Messaging/RabbitMqPublisher.cs`, `Messaging/OutboxSignal.cs`, `Messaging/OutboxPublisherBackgroundService.cs`.
  - `Endpoints/SubmissionEndpoints.cs` & `Program.cs`.
- **Consumer & Background Worker (`src/EduSubmit.Grading.Worker/`)**:
  - `Messaging/RabbitMqOptions.cs`, `Messaging/RabbitMqTopologyInitializer.cs`, `Messaging/RetryHeaderParser.cs`.
  - `Services/IGradingReadinessGateway.cs`, `Services/GrpcGradingReadinessGateway.cs`, `Services/GradingMessageProcessor.cs`, `Services/MessageProcessingResult.cs`.
  - `Consumers/GradingRequestConsumer.cs`, `Worker.cs`, `Program.cs`.
  - Tái sử dụng trực tiếp file hợp đồng gRPC dùng chung `contracts/grpc/grading/v1/grading.proto` (`GrpcServices="Client"`).

---

## 10. Hướng dẫn chạy và kiểm thử thực tế

### 10.1. Điều kiện môi trường

- .NET 10 SDK (`dotnet --version`), Docker Desktop (Linux engine), file `.env` có `MSSQL_SA_PASSWORD`.
- Windows Service `RabbitMQ` (RabbitMQ Server 4.4.2) đang chạy trên cổng `5672` và Management UI `15672`.
- Cấu hình RabbitMQ đọc từ `appsettings.json` hoặc ghi đè bằng biến môi trường (`RabbitMQ__HostName`, `RabbitMQ__Port`, `RabbitMQ__VirtualHost`, `RabbitMQ__UserName`, `RabbitMQ__Password`). Trên `localhost` môi trường `Development`, hệ thống cho phép bỏ trống user/password để dùng mặc định cục bộ của RabbitMQ; ngoài `localhost` hoặc môi trường Production bắt buộc cung cấp biến môi trường xác thực.

### 10.2. Các cửa sổ PowerShell khởi chạy độc lập (tại `D:\Projects\EduSubmit`)

**Terminal 1 – Khởi động SQL Server và kiểm tra RabbitMQ:**

```powershell
docker compose up -d sqlserver
Test-NetConnection -ComputerName localhost -Port 1433
Get-Service RabbitMQ
Test-NetConnection -ComputerName localhost -Port 5672
```

**Terminal 2 – Chạy Grading gRPC Service (`http://localhost:5003`):**

```powershell
dotnet run --project .\src\EduSubmit.Grading.Service\EduSubmit.Grading.Service.csproj
```

**Terminal 3 – Chạy Submission API (`http://localhost:5001` – REST + GraphQL + gRPC Client + RabbitMQ Outbox Producer):**

```powershell
$env:ConnectionStrings__EduSubmit = "Server=localhost,1433;Database=EduSubmitDb;User Id=sa;Password=THAY_BANG_MAT_KHAU_TRONG_FILE_ENV;TrustServerCertificate=True;Encrypt=False"
$env:Grpc__GradingServiceUrl = "http://localhost:5003"
dotnet run --project .\src\EduSubmit.Submission.Api\EduSubmit.Submission.Api.csproj
```

**Terminal 4 – Chạy Grading Worker Service (RabbitMQ Consumer + gRPC Client):**

```powershell
$env:DOTNET_ENVIRONMENT = "Development"
$env:Grpc__GradingServiceUrl = "http://localhost:5003"
dotnet run --project .\src\EduSubmit.Grading.Worker\EduSubmit.Grading.Worker.csproj
```

*(Tùy chọn cho kiểm thử hồi quy Tuần 2)* **Terminal 5 – Chạy Notification Service (`http://localhost:5002`):**

```powershell
dotnet run --project .\src\EduSubmit.Notification.Service\EduSubmit.Notification.Service.csproj --urls http://localhost:5002
```

### 10.3. Kiểm thử và theo dõi hàng đợi

Tại một cửa sổ PowerShell riêng ở `D:\Projects\EduSubmit`:

1. **Chạy toàn bộ unit test (43 test: 18 Grading Service + 25 Grading Worker/Contracts/Outbox):**
   ```powershell
   dotnet test .\EduSubmit.sln
   ```
2. **Chạy kiểm thử end-to-end RabbitMQ (Tests A, B, C1, C2, G):**
   ```powershell
   pwsh -NoProfile -File .\tests\RabbitMqSmokeTest.ps1
   ```
3. **Kiểm thử kịch bản chịu lỗi**:
   - **Test D (dừng Worker → durable queue giữ message → chạy lại Worker)**:
     ```powershell
     # Dừng Terminal 4 (Ctrl+C), sau đó chạy:
     pwsh -NoProfile -File .\tests\RabbitMqSmokeTest.ps1 -Mode WorkerPaused
     # Khởi động lại Terminal 4, sau đó chạy:
     pwsh -NoProfile -File .\tests\RabbitMqSmokeTest.ps1 -Mode WorkerResumed
     ```
   - **Test E (dừng Grading Service → retry 3 lần qua Retry Queue → DLQ)**:
     ```powershell
     # Dừng Terminal 2 (Ctrl+C), sau đó chạy:
     pwsh -NoProfile -File .\tests\RabbitMqSmokeTest.ps1 -Mode GradingDown
     # Khởi động lại Terminal 2 sau khi xong.
     ```
   - **Test F (mô phỏng RabbitMQ không kết nối được bằng cổng tạm `5699`, không cần dừng Windows Service RabbitMQ)**:
     ```powershell
     # Chạy Terminal 3 với $env:RabbitMQ__Port = "5699", sau đó chạy:
     pwsh -NoProfile -File .\tests\RabbitMqSmokeTest.ps1 -Mode BrokerDown -CorrelationId "test-f-outbox-verify"
     # Chạy lại Terminal 3 với $env:RabbitMQ__Port = "5672", sau đó chạy:
     pwsh -NoProfile -File .\tests\RabbitMqSmokeTest.ps1 -Mode BrokerRecovered -CorrelationId "test-f-outbox-verify"
     ```
4. **Chạy kiểm thử hồi quy Tuần 1–4**:
   ```powershell
   pwsh -NoProfile -File .\tests\GrpcSmokeTest.ps1
   pwsh -NoProfile -File .\tests\GraphQLSmokeTest.ps1
   ```
5. **Theo dõi hàng đợi bằng Management UI và CLI**:
   - Mở trình duyệt tới `http://localhost:15672` → tab **Queues and Streams** để xem các cột `Ready`, `Unacked`, `Total`, `Consumers` cho `edusubmit.grading.requests`, `edusubmit.grading.requests.retry` và `edusubmit.grading.requests.dlq`.
   - Hoặc dùng CLI:
     ```powershell
     & "C:\Program Files\RabbitMQ Server\rabbitmq_server-4.4.2\sbin\rabbitmqctl.bat" list_queues name durable messages_ready messages_unacknowledged messages consumers
     ```

---

## 11. Kết luận: Xử lý đồng bộ và xử lý bất đồng bộ trong EduSubmit

| Tiêu chí | Xử lý đồng bộ (REST → gRPC trực tiếp ở Tuần 4) | Xử lý bất đồng bộ (REST → Outbox → RabbitMQ → Worker → gRPC ở Tuần 5) |
|---|---|---|
| **Trải nghiệm khi nộp bài** | Client phải chờ toàn bộ chuỗi xử lý hoàn tất mới nhận phản hồi. | API lưu DB + Outbox và trả `HTTP 201` gần như tức thời (~44 ms). |
| **Khi dịch vụ chấm bài tạm dừng** | Yêu cầu trực tiếp thất bại ngay (`HTTP 503`). | Bài nộp vẫn lưu an toàn, RabbitMQ + Retry Queue tự động thử lại và lưu DLQ nếu hết lượt. |
| **Khi RabbitMQ tạm gián đoạn** | Không áp dụng. | Transactional Outbox giữ lại bản ghi trong SQL Server với exponential backoff và tự phát hành khi broker hồi phục. |
| **Khả năng mở rộng (Scaling)** | Bị giới hạn bởi số kết nối HTTP đang chờ đồng thời trên API. | Dễ dàng chạy thêm nhiều instance `EduSubmit.Grading.Worker` cùng đọc từ Work Queue với `prefetchCount = 1`. |
| **Phù hợp cho tác vụ nào trong EduSubmit** | Tra cứu tức thì mức độ sẵn sàng (`GET /api/submissions/{id}/grading-readiness`). | Đưa bài nộp mới vào dây chuyền xử lý nền ngay sau `POST /api/assignments/{id}/submissions`. |

Việc kết hợp **Transactional Outbox + RabbitMQ Work Queue + .NET Worker Service + gRPC** giúp EduSubmit tách biệt rõ ràng giữa **luồng tiếp nhận bài nộp nhanh, bền vững** và **luồng xử lý chấm bài chạy nền có thể mở rộng và chịu lỗi**, tạo nền tảng vững chắc cho kiến trúc Event-driven / Pub-Sub ở chương tiếp theo.
