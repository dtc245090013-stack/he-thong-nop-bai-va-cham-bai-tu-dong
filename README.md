# EduSubmit – Hệ thống nộp bài và chấm bài tự động

Hệ thống nộp bài và chấm bài tự động – nền tảng C# / .NET 10, ASP.NET Core Minimal API, SQL Server, SignalR và GraphQL (Hot Chocolate).

## Tiến độ theo lộ trình môn học

- **Tuần 1 – Chương 2 (RESTful API & SQL Server)**: Hoàn thành `EduSubmit.Submission.Api` với Minimal API, EF Core 10, SQL Server Docker, Migration, DbSeeder và các REST API nộp/tra cứu bài.
- **Tuần 2 – Chương 3 (SignalR Real-time)**: Hoàn thành `EduSubmit.Notification.Service` (Hub `/hubs/submissions`, nhóm theo sinh viên, API thử nghiệm thông báo) và frontend React + TypeScript (`frontend/edusubmit-client`).
- **Tuần 3 – Chương 4 (REST API & GraphQL)**: Tích hợp GraphQL bằng **Hot Chocolate 16.8.0** trực tiếp vào `EduSubmit.Submission.Api` tại endpoint `/graphql`, giữ nguyên toàn bộ REST API và bổ sung tài liệu so sánh REST và GraphQL ([docs/chuong-4-rest-va-graphql.md](docs/chuong-4-rest-va-graphql.md)).

## Phạm vi hoàn thành trong Tuần 1

- ASP.NET Core **Minimal API** trên .NET 10.
- SQL Server chạy bằng Docker Compose để máy phát triển không cần cài SQL Server trực tiếp.
- Entity Framework Core 10 và Code First Migrations.
- Các API nghiệp vụ tối thiểu của đề tài:
  - `GET /api/assignments`
  - `POST /api/assignments/{assignmentId}/submissions`
  - `GET /api/submissions/{submissionId}`
  - `GET /api/students/{studentId}/submissions`
- Kiểm tra dữ liệu đầu vào, HTTP status code, logging cơ bản.
- Có dữ liệu mẫu cho sinh viên và bài tập khi khởi động lần đầu.

## 1. Yêu cầu môi trường

- .NET 10 SDK.
- Git for Windows.
- Docker Desktop chạy với WSL 2 backend và Linux containers.
- PowerShell 7 được khuyến nghị.

## 2. Khởi động SQL Server

Tại thư mục gốc `EduSubmit`:

```powershell
Copy-Item .env.example .env
notepad .env
```

Mở `.env`, đổi `MSSQL_SA_PASSWORD` thành mật khẩu mạnh riêng của bạn. Không commit file `.env` lên GitHub.

Khởi chạy SQL Server:

```powershell
docker compose up -d
```

Kiểm tra container:

```powershell
docker compose ps
docker compose logs --tail 50 sqlserver
```

Chờ log SQL Server cho biết dịch vụ đã sẵn sàng nhận kết nối. Cổng máy Windows là `1433`.

## 3. Cấu hình connection string cho Submission API

Trong cùng cửa sổ PowerShell sẽ chạy API, nhập:

```powershell
$env:ConnectionStrings__EduSubmit = "Server=localhost,1433;Database=EduSubmitDb;User Id=sa;Password=THAY_BANG_MAT_KHAU_TRONG_FILE_ENV;TrustServerCertificate=True;Encrypt=False"
```

Thay `THAY_BANG_MAT_KHAU_TRONG_FILE_ENV` bằng đúng mật khẩu trong `.env`. Đây là biến môi trường chỉ tồn tại trong cửa sổ PowerShell hiện tại, không được lưu vào mã nguồn.

## 4. Restore package và tạo database migration

Chạy từ thư mục gốc:

```powershell
dotnet restore .\EduSubmit.sln
```

Kiểm tra Entity Framework CLI:

```powershell
dotnet ef --version
```

Nếu chưa cài `dotnet-ef`:

```powershell
dotnet tool install --global dotnet-ef --version 10.0.15
```

Nếu đã cài một phiên bản khác, cập nhật:

```powershell
dotnet tool update --global dotnet-ef --version 10.0.15
```

Tạo migration đầu tiên và cập nhật database:

```powershell
dotnet ef migrations add InitialCreate --project .\src\EduSubmit.Submission.Api\EduSubmit.Submission.Api.csproj

dotnet ef database update --project .\src\EduSubmit.Submission.Api\EduSubmit.Submission.Api.csproj
```

Migration được tạo trong thư mục `src/EduSubmit.Submission.Api/Migrations`. Hãy commit thư mục này lên GitHub vì đây là lịch sử thay đổi cấu trúc database.

## 5. Build và chạy API

```powershell
dotnet build .\EduSubmit.sln
```

Có hai cách chạy API.

### Cách A – Chạy API trực tiếp bằng .NET

Giữ biến môi trường connection string đã thiết lập ở bước 3, sau đó chạy:

```powershell
dotnet run --project .\src\EduSubmit.Submission.Api\EduSubmit.Submission.Api.csproj
```

Project có `launchSettings.json` cấu hình `http://localhost:5001`.

### Cách B – Chạy API trong Docker

Dừng tiến trình API chạy trực tiếp trên máy (nếu đang chạy) để giải phóng cổng `5001`. Sau khi đã tạo migration (bước 4) và đã tạo file `.env` (bước 2), chạy:

```powershell
docker compose up -d --build
```

Compose sẽ chạy SQL Server và Submission API. Trong network nội bộ, API kết nối tới SQL Server bằng service name `sqlserver`; trên máy Windows, API được công bố tại cổng `5001`.

Kiểm tra:

```powershell
docker compose ps
docker compose logs -f submission-api
```

Kết quả mong đợi khi API sẵn sàng:

```text
Now listening on: http://localhost:5001
Application started.
```

Trong môi trường Development, OpenAPI JSON có tại:

- `http://localhost:5001/openapi/v1.json`

## 6. API và ví dụ kiểm thử

### 6.1. Lấy danh sách bài tập

```http
GET http://localhost:5001/api/assignments
```

Trả về `200 OK` và danh sách bài tập mẫu.

### 6.2. Nộp bài

```http
POST http://localhost:5001/api/assignments/1/submissions
Content-Type: application/json

{
  "studentCode": "SV001",
  "repositoryUrl": "https://github.com/example/student-assignment"
}
```

Trả về `201 Created` cùng thông tin bài nộp. `studentCode` phải tồn tại trong bảng Students; dữ liệu mẫu gồm `SV001` và `SV002`.

### 6.3. Tra cứu bài nộp

```http
GET http://localhost:5001/api/submissions/1
```

Trả về `200 OK` nếu tìm thấy, hoặc `404 Not Found` nếu không tồn tại.

### 6.4. Tra cứu bài nộp theo sinh viên

```http
GET http://localhost:5001/api/students/1/submissions
```

`studentId` là khóa số nguyên trong bảng Students. Có thể lấy ID qua phần `studentId` trong phản hồi của API nộp bài.

### 6.5. Health endpoint

```http
GET http://localhost:5001/health
```

Endpoint này xác nhận tiến trình API đang phản hồi; chưa phải readiness check cho SQL Server.

## 7. Chạy smoke test bằng PowerShell

Khi API đang chạy, mở cửa sổ PowerShell khác tại thư mục gốc và thực hiện:

```powershell
.\tests\SmokeTest.ps1
```

Hoặc mở `tests/requests.http` trong VS Code với REST Client để gửi từng request.

## 8. Dừng các container

```powershell
docker compose down
```

Dữ liệu database nằm trong named volume `edusubmit_sqlserver_data`, vì vậy lệnh trên không xóa dữ liệu.

> Không dùng `docker compose down -v` trừ khi bạn chủ ý xóa toàn bộ dữ liệu SQL Server phát triển.

## 9. Ghi chú thiết kế

- API dùng Minimal API (`MapGet`, `MapPost`), không dùng Controller.
- `Submission` có trạng thái ban đầu `Submitted`; việc chấm điểm tự động sẽ được bổ sung cùng RabbitMQ và Grading Worker ở Chương 6.
- Điểm (`Score`) và nhận xét (`Feedback`) có thể null trước khi chấm.
- Dữ liệu mẫu chỉ được thêm khi bảng tương ứng chưa có dữ liệu.
- Mỗi lần ứng dụng chạy ở Development, EF Core áp dụng các migration đã có và kiểm tra dữ liệu mẫu.
- Không lưu mật khẩu thật trong `appsettings.json`, source code hoặc GitHub.

## 10. Commit Tuần 1 lên GitHub

Sau khi đã build, migration và smoke test thành công, kiểm tra `git status` để chắc chắn file `.env` không xuất hiện trong danh sách. Sau đó:

```powershell
git add .
git status
git commit -m "feat(ch02): complete Week 1 REST API and SQL Server"
git push -u origin main
```

Nếu repository chưa có remote `origin`, thêm remote bằng URL repository của bạn trước khi push:

```powershell
git remote add origin https://github.com/OWNER/REPOSITORY.git
```

---

## 11. Tuần 2 – Chương 3: Thông báo thời gian thực bằng SignalR

Đã triển khai song song với Submission API:

- **Dịch vụ thông báo**: `src/EduSubmit.Notification.Service`
  - SignalR Hub tại `/hubs/submissions`, chia nhóm kết nối theo `studentId`.
  - Health check tại `/health`.
  - Endpoint thử nghiệm gửi thông báo (Development): `POST /api/dev/notifications/students/{studentId}`.
- **Frontend React + TypeScript**: `frontend/edusubmit-client` (mặc định chạy ở `http://localhost:5173`, kết nối Hub tại `http://localhost:5002/hubs/submissions` với cơ chế tự động kết nối lại).

---

## 12. Tuần 3 – Chương 4: REST API và GraphQL

### 12.1. Mục tiêu Tuần 3

- Tích hợp **GraphQL** trực tiếp vào `EduSubmit.Submission.Api` song song với các **REST API** hiện có mà không làm ảnh hưởng chức năng Tuần 1 và Tuần 2.
- Triển khai các truy vấn GraphQL đọc dữ liệu thực tế từ SQL Server thông qua Entity Framework Core (`AsNoTracking()`, `async/await`, `CancellationToken`, projection tránh N+1 query).
- Kiểm thử thực tế cả REST API và GraphQL, đối chiếu tính nhất quán dữ liệu và xây dựng tài liệu so sánh REST vs GraphQL.

### 12.2. Công nghệ và Endpoint GraphQL

- **Thư viện GraphQL**: **Hot Chocolate** (`HotChocolate.AspNetCore` phiên bản `16.8.0`).
- **Mã nguồn**:
  - Cấu hình đăng ký GraphQL Server và ánh xạ endpoint: `src/EduSubmit.Submission.Api/Program.cs`.
  - Các resolver truy vấn và kiểu GraphQL (`AssignmentGraphQl`, `SubmissionGraphQl`): `src/EduSubmit.Submission.Api/GraphQL/Query.cs`.
- **Địa chỉ GraphQL** (khi Submission API chạy tại `http://localhost:5001`):
  - GraphQL endpoint & **Nitro IDE** (trên trình duyệt ở môi trường Development): `http://localhost:5001/graphql`
  - Schema SDL: `http://localhost:5001/graphql?sdl`

### 12.3. Danh sách các GraphQL Query đã triển khai

| Query | Tham số | Kiểu trả về | Mô tả |
|---|---|---|---|
| `assignments` | Không | `[AssignmentGraphQl!]!` | Lấy danh sách bài tập, sắp xếp theo `id` tăng dần |
| `assignmentById` | `id: Int!` | `AssignmentGraphQl` | Lấy chi tiết một bài tập theo ID (trả `null` nếu không tồn tại) |
| `submissionById` | `id: Int!` | `SubmissionGraphQl` | Lấy chi tiết một bài nộp kèm `assignmentTitle` và `studentCode` (trả `null` nếu không tồn tại) |
| `studentSubmissions` | `studentId: Int!` | `[SubmissionGraphQl!]!` | Lấy danh sách bài nộp của một sinh viên, sắp xếp theo `submittedAt` giảm dần |

### 12.4. Hướng dẫn chạy và kiểm thử Tuần 3

1. **Khởi động Docker Desktop và SQL Server** tại thư mục gốc `EduSubmit`:

   ```powershell
   docker compose up -d sqlserver
   docker compose ps
   Test-NetConnection -ComputerName localhost -Port 1433
   ```

2. **Thiết lập biến môi trường chuỗi kết nối và chạy Submission API** (thay placeholder bằng mật khẩu trong file `.env`):

   ```powershell
   $env:ConnectionStrings__EduSubmit = "Server=localhost,1433;Database=EduSubmitDb;User Id=sa;Password=THAY_BANG_MAT_KHAU_TRONG_FILE_ENV;TrustServerCertificate=True;Encrypt=False"
   dotnet run --project .\src\EduSubmit.Submission.Api\EduSubmit.Submission.Api.csproj
   ```

3. **Chạy kiểm thử tự động REST API + GraphQL** ở một cửa sổ PowerShell khác:

   ```powershell
   pwsh -NoProfile -File .\tests\GraphQLSmokeTest.ps1
   ```

4. **Kiểm thử thủ công**:
   - Mở trình duyệt tới `http://localhost:5001/graphql` (Nitro IDE) để duyệt Schema và chạy truy vấn trực tiếp.
   - Hoặc mở `tests/graphql-requests.http` trong VS Code (REST Client) để gửi lần lượt các truy vấn GraphQL mẫu.

Ví dụ truy vấn GraphQL mẫu:

```graphql
query {
  assignments {
    id
    title
    description
    dueDate
    createdAt
  }
}
```

### 12.5. Tài liệu so sánh REST API và GraphQL

Xem phân tích chi tiết (khái niệm, bảng so sánh, ví dụ thực tế trên EduSubmit, đánh giá lựa chọn kiến trúc và kết quả kiểm thử) tại:

- [Chương 4 – REST API và GraphQL trong hệ thống EduSubmit](docs/chuong-4-rest-va-graphql.md)
