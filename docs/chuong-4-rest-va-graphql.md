# Chương 4 – REST API và GraphQL trong hệ thống EduSubmit

Tài liệu này trình bày cơ sở lý thuyết, cách triển khai thực tế và so sánh trực tiếp giữa **REST API** và **GraphQL** trong dịch vụ `EduSubmit.Submission.Api` thuộc dự án **EduSubmit – Hệ thống nộp bài và chấm bài tự động** (nền tảng .NET 10, ASP.NET Core Minimal API, Entity Framework Core, SQL Server và Hot Chocolate).

---

## 1. REST API là gì?

### 1.1. Khái niệm REST

**REST** (*Representational State Transfer*) là một phong cách kiến trúc phần mềm cho các hệ thống phân tán do Roy Fielding đề xuất. Một API tuân theo các nguyên tắc REST (thường gọi là **RESTful API**) có các đặc trưng chính:

- **Client – Server**: Tách biệt giao diện người dùng (client) và nơi lưu trữ/xử lý dữ liệu (server).
- **Stateless (Phi trạng thái)**: Mỗi HTTP request từ client mang đầy đủ thông tin cần thiết để server xử lý; server không lưu trạng thái phiên làm việc giữa các request.
- **Định danh tài nguyên bằng URI**: Mỗi đối tượng nghiệp vụ (như bài tập, bài nộp, sinh viên) được biểu diễn thành một **Resource** có địa chỉ rõ ràng.
- **Giao diện đồng nhất (Uniform Interface)**: Sử dụng chuẩn các phương thức HTTP và mã trạng thái HTTP để thể hiện hành động và kết quả.

### 1.2. Resource, Endpoint, HTTP Methods và JSON Response

- **Resource (Tài nguyên)**: Thực thể dữ liệu mà hệ thống quản lý. Trong EduSubmit, các tài nguyên chính gồm `assignments` (bài tập), `submissions` (bài nộp) và `students` (sinh viên).
- **Endpoint**: Đường dẫn URL cụ thể gắn với một tài nguyên, ví dụ `/api/assignments` hoặc `/api/submissions/{submissionId}`.
- **HTTP Methods**:
  - `GET`: Đọc dữ liệu (an toàn, không làm thay đổi dữ liệu).
  - `POST`: Tạo mới tài nguyên (ví dụ sinh viên nộp bài mới).
  - `PUT` / `PATCH`: Cập nhật toàn bộ hoặc một phần tài nguyên.
  - `DELETE`: Xóa tài nguyên.
- **HTTP Status Codes**: Phản ánh kết quả xử lý chuẩn hóa (`200 OK`, `201 Created`, `400 Bad Request`, `404 Not Found`, `500 Internal Server Error`).
- **JSON Response**: Dữ liệu trả về có cấu trúc JSON cố định do server quyết định theo từng endpoint (thông qua các DTO như `AssignmentResponse`, `SubmissionResponse`).

### 1.3. Cách REST API hoạt động trong EduSubmit

Trong `EduSubmit.Submission.Api`, REST API được xây dựng bằng **ASP.NET Core Minimal API** (tách riêng trong `Endpoints/AssignmentEndpoints.cs` và `Endpoints/SubmissionEndpoints.cs`) và truy vấn SQL Server thông qua `AppDbContext` (EF Core 10):

| Method | Endpoint | Chức năng | Mã trạng thái chính |
|---|---|---|---|
| `GET` | `/health` | Kiểm tra dịch vụ đang hoạt động | `200 OK` |
| `GET` | `/api/assignments` | Lấy danh sách bài tập | `200 OK` |
| `POST` | `/api/assignments/{assignmentId}/submissions` | Sinh viên nộp bài tập | `201 Created`, `400 Bad Request`, `404 Not Found` |
| `GET` | `/api/submissions/{submissionId}` | Tra cứu chi tiết một bài nộp | `200 OK`, `404 Not Found` |
| `GET` | `/api/students/{studentId}/submissions` | Tra cứu lịch sử bài nộp của một sinh viên | `200 OK`, `404 Not Found` |

Ngoài ra, trong môi trường Development, tài liệu OpenAPI JSON được cung cấp tại `GET /openapi/v1.json`.

---

## 2. GraphQL là gì?

### 2.1. Khái niệm GraphQL

**GraphQL** là một **ngôn ngữ truy vấn cho API** (query language) đồng thời là **runtime phía server** để thực thi truy vấn dựa trên một hệ thống kiểu dữ liệu định nghĩa chặt chẽ (**strongly-typed schema**). Thay vì cung cấp nhiều URL cố định như REST, GraphQL thường chỉ mở **một endpoint duy nhất** (ví dụ `/graphql`) và cho phép client mô tả chính xác cấu trúc cùng các trường dữ liệu mình cần nhận về.

### 2.2. Các thành phần cốt lõi trong GraphQL

- **Schema (Lược đồ)**: Bản hợp đồng dữ liệu định nghĩa toàn bộ kiểu dữ liệu (Object types, Scalars), các truy vấn được hỗ trợ và kiểu trả về. Schema có thể biểu diễn bằng **SDL (Schema Definition Language)**.
- **Query (Truy vấn)**: Thao tác chỉ đọc dữ liệu từ server (tương đương nhóm thao tác đọc `GET` trong REST).
- **Resolver (Bộ giải quyết dữ liệu)**: Hàm phía server chịu trách nhiệm lấy dữ liệu thực tế cho từng trường trong Query (trong EduSubmit là các phương thức `async` trong `GraphQL/Query.cs` truy vấn SQL Server qua EF Core).
- **Field (Trường dữ liệu)**: Thuộc tính cụ thể trên một kiểu dữ liệu (ví dụ `id`, `title`, `dueDate`, `status`, `score`). Client chỉ chọn những field cần dùng và server chỉ trả về đúng các field đó.

### 2.3. Vai trò của Hot Chocolate trong EduSubmit

**Hot Chocolate** (`HotChocolate.AspNetCore` phiên bản `16.8.0`) là thư viện GraphQL Server chuẩn mực cho hệ sinh thái .NET. Trong dự án EduSubmit, Hot Chocolate đảm nhiệm các vai trò:

1. **Tự động sinh GraphQL Schema (Code-first / Annotation-based)**: Từ lớp C# `Query` và hai kiểu record `AssignmentGraphQl`, `SubmissionGraphQl`, Hot Chocolate tự sinh SDL schema hoàn chỉnh tại `/graphql?sdl`.
2. **Tích hợp Dependency Injection với ASP.NET Core & EF Core**: Tự động tiêm `AppDbContext` và `CancellationToken` vào từng resolver, đồng thời đảm bảo thực thi an toàn với `DbContext` ngay cả khi client gửi truy vấn gộp nhiều trường trong cùng một request.
3. **Kiểm tra hợp lệ truy vấn (Validation) & Phân tích chi phí (`@cost`)**: Từ chối các truy vấn sai cú pháp hoặc yêu cầu trường không tồn tại trước khi chạm tới cơ sở dữ liệu.
4. **Cung cấp GraphQL IDE tích hợp (Nitro IDE)**: Khi chạy ở môi trường Development, truy cập trình duyệt vào `http://localhost:5001/graphql` sẽ mở ngay Nitro IDE để xem Schema và thử nghiệm truy vấn trực quan.

### 2.4. Cách GraphQL hoạt động trong EduSubmit

GraphQL được tích hợp trực tiếp vào `EduSubmit.Submission.Api` tại endpoint duy nhất `/graphql` (không tách microservice riêng trong phạm vi Tuần 3):

- Đăng ký dịch vụ trong `Program.cs`:
  ```csharp
  builder.Services
      .AddGraphQLServer()
      .AddQueryType<Query>()
      .ModifyRequestOptions(options =>
          options.IncludeExceptionDetails = builder.Environment.IsDevelopment());
  ```
- Ánh xạ endpoint trong `Program.cs`:
  ```csharp
  app.MapGraphQL("/graphql");
  ```
- Khai báo 4 Query trong `GraphQL/Query.cs` (mọi truy vấn đều dùng `AsNoTracking()`, `async/await`, `CancellationToken` và projection `.Select(...)` trực tiếp sang `AssignmentGraphQl` / `SubmissionGraphQl` để tạo 1 câu SQL `SELECT`/`INNER JOIN` duy nhất, tránh N+1 query và không để lộ dữ liệu nhạy cảm):

```graphql
type Query {
  assignments: [AssignmentGraphQl!]!
  assignmentById(id: Int!): AssignmentGraphQl
  submissionById(id: Int!): SubmissionGraphQl
  studentSubmissions(studentId: Int!): [SubmissionGraphQl!]!
}

type AssignmentGraphQl {
  id: Int!
  title: String!
  description: String!
  dueDate: DateTime!
  createdAt: DateTime!
}

type SubmissionGraphQl {
  id: Int!
  assignmentId: Int!
  assignmentTitle: String!
  studentId: Int!
  studentCode: String!
  repositoryUrl: String!
  submittedAt: DateTime!
  status: String!
  score: Decimal
  feedback: String
}
```

---

## 3. So sánh REST API và GraphQL

| Tiêu chí | REST API | GraphQL |
|---|---|---|
| **Cách truy cập dữ liệu** | Dựa trên tài nguyên (Resource-oriented); kết hợp URL và HTTP method (`GET`, `POST`, `PUT`, `DELETE`). | Dựa trên đồ thị/lược đồ (Query-oriented); gửi câu truy vấn khai báo cấu trúc dữ liệu mong muốn. |
| **Endpoint** | Nhiều endpoint theo từng tài nguyên/nghiệp vụ (`/api/assignments`, `/api/submissions/{id}`, `/api/students/{id}/submissions`). | Một endpoint duy nhất (`/graphql`) phục vụ toàn bộ truy vấn theo schema. |
| **Cấu trúc response** | Cố định theo thiết kế DTO của từng endpoint phía server (`AssignmentResponse`, `SubmissionResponse`). | Linh hoạt theo đúng các field mà client yêu cầu trong câu query. |
| **Lấy nhiều loại dữ liệu** | Thường phải gửi nhiều HTTP request tuần tự hoặc tạo endpoint tổng hợp riêng cho từng màn hình. | Có thể gộp nhiều truy vấn (ví dụ `assignments` và `studentSubmissions`) trong **một HTTP request duy nhất**. |
| **Over-fetching** (lấy thừa dữ liệu) | Dễ xảy ra vì endpoint luôn trả toàn bộ trường của DTO dù client chỉ cần 1–2 trường. | Hạn chế tối đa vì client chỉ liệt kê các trường cần hiển thị. |
| **Under-fetching** (lấy thiếu dữ liệu) | Dễ xảy ra khi một màn hình cần dữ liệu từ nhiều tài nguyên liên quan, buộc client gọi thêm nhiều API. | Giảm thiểu rõ rệt nhờ khả năng gộp nhiều trường/tài nguyên trong cùng một truy vấn. |
| **Caching** | Tận dụng trực tiếp cơ chế HTTP caching (`GET`, URL, `ETag`, `Cache-Control`, CDN/reverse proxy). | Khó tận dụng HTTP cache mặc định vì đa số request dùng `POST /graphql`; thường phải cache ở tầng client (Apollo/Relay) hoặc persisted queries. |
| **Xử lý lỗi & HTTP Status** | Dùng chuẩn mã trạng thái HTTP (`200`, `201`, `400`, `404`, `500`) rõ ràng theo ngữ nghĩa HTTP. | Thường trả JSON chứa cặp `{ "data": ..., "errors": [...] }`; dữ liệu không tìm thấy ở trường nullable thường trả `200 OK` với `null` hoặc `[]`; truy vấn sai schema trả `errors` (Hot Chocolate 16 trả `400` với `application/graphql-response+json`). |
| **Độ phức tạp triển khai** | Đơn giản, quen thuộc, ít phụ thuộc thư viện ngoài; dễ kiểm thử bằng curl/Postman/OpenAPI. | Cao hơn: cần thiết kế schema, quản lý N+1 query (DataLoader/projection), giới hạn độ sâu/chi phí query (`@cost`) và cấu hình bảo mật truy vấn. |
| **Trường hợp sử dụng phù hợp** | CRUD chuẩn, thao tác ghi dữ liệu (`POST`), upload file, webhook, health check, API công khai cần HTTP caching mạnh. | Dashboard phức tạp, ứng dụng web/mobile cần tối ưu băng thông, nhiều loại client cần cấu trúc dữ liệu khác nhau từ cùng một backend. |

---

## 4. So sánh trực quan bằng ví dụ thực tế trong EduSubmit

Các ví dụ dưới đây được lấy từ **kết quả chạy thực tế** của `EduSubmit.Submission.Api` kết nối với SQL Server (`EduSubmitDb`).

### 4.1. Ví dụ 1 – Nghiệp vụ lấy danh sách bài tập

Giả sử màn hình chọn bài tập trên giao diện sinh viên chỉ cần hiển thị **mã bài tập (`id`)** và **tiêu đề (`title`)**.

#### Cách làm với REST API

**Request:**

```http
GET http://localhost:5001/api/assignments
```

**Response thực tế (HTTP `200 OK`):**

```json
[
  {
    "id": 1,
    "title": "Bai tap C# co ban",
    "description": "Lam quen voi bien, kieu du lieu, dieu kien va vong lap.",
    "dueDate": "2026-11-29T15:45:08.2754405+00:00",
    "createdAt": "2026-11-22T15:45:08.2754405+00:00"
  },
  {
    "id": 2,
    "title": "Lap trinh huong doi tuong",
    "description": "Thuc hanh class, object, dong goi va ke thua.",
    "dueDate": "2026-12-06T15:45:08.2754405+00:00",
    "createdAt": "2026-11-22T15:45:08.2754405+00:00"
  },
  {
    "id": 3,
    "title": "Phat trien ung dung phan tan",
    "description": "Xay dung RESTful API bang ASP.NET Core Minimal API.",
    "dueDate": "2026-12-13T15:45:08.2754405+00:00",
    "createdAt": "2026-11-22T15:45:08.2754405+00:00"
  }
]
```

> **Nhận xét:** Dù client chỉ cần `id` và `title`, REST endpoint vẫn luôn trả về cả `description`, `dueDate`, `createdAt` — đây chính là hiện tượng **over-fetching**.

#### Cách làm với GraphQL

**Query (khi cần đầy đủ 5 trường):**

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

**Query (khi chỉ cần `id` và `title`):**

```graphql
query {
  assignments {
    id
    title
  }
}
```

**Response thực tế cho truy vấn chọn lọc (HTTP `200 OK`):**

```json
{
  "data": {
    "assignments": [
      { "id": 1, "title": "Bai tap C# co ban" },
      { "id": 2, "title": "Lap trinh huong doi tuong" },
      { "id": 3, "title": "Phat trien ung dung phan tan" }
    ]
  }
}
```

> **Giải thích:** Trong GraphQL, client tự khai báo danh sách field trong `{ ... }`. Hot Chocolate chỉ tuần tự hóa (serialize) đúng `id` và `title` vào JSON trả về, giúp giảm dung lượng payload truyền qua mạng mà backend không cần viết thêm endpoint kiểu `/api/assignments/summary`.

---

### 4.2. Ví dụ 2 – Chi tiết bài nộp và màn hình tổng quan của sinh viên

#### A. Tra cứu chi tiết một bài nộp

- **REST:** `GET http://localhost:5001/api/submissions/1`
- **GraphQL:**

```graphql
query {
  submissionById(id: 1) {
    id
    assignmentId
    assignmentTitle
    studentId
    studentCode
    repositoryUrl
    submittedAt
    status
    score
    feedback
  }
}
```

**Response GraphQL thực tế (HTTP `200 OK`):**

```json
{
  "data": {
    "submissionById": {
      "id": 1,
      "assignmentId": 1,
      "assignmentTitle": "Bai tap C# co ban",
      "studentId": 1,
      "studentCode": "SV001",
      "repositoryUrl": "https://github.com/example/student-assignment",
      "submittedAt": "2026-11-22T15:47:03.7563411Z",
      "status": "Submitted",
      "score": null,
      "feedback": null
    }
  }
}
```

Cả REST và GraphQL trả về cùng một dữ liệu nhất quán từ SQL Server (trong đó `DateTimeOffset` ở REST hiển thị dạng `+00:00`, còn scalar `DateTime` của Hot Chocolate hiển thị chuẩn UTC `Z` — biểu diễn cùng một thời điểm).

Khác biệt đáng chú ý khi dữ liệu **không tồn tại** (ví dụ `id = 999999`):
- REST `GET /api/submissions/999999` trả HTTP **`404 Not Found`** kèm JSON `{ "message": "Không tìm thấy bài nộp có ID 999999." }`.
- GraphQL `submissionById(id: 999999)` trả HTTP **`200 OK`** với `{ "data": { "submissionById": null } }` (không phát sinh lỗi `errors` vì schema khai báo kiểu trả về nullable `SubmissionGraphQl`). Tương tự, `studentSubmissions(studentId: 999999)` trả `{ "data": { "studentSubmissions": [] } }` trong khi REST `GET /api/students/999999/submissions` kiểm tra sự tồn tại sinh viên và trả `404 Not Found`.

#### B. Tải đồng thời danh sách bài tập và lịch sử nộp bài của sinh viên

Giả sử trang Dashboard của sinh viên `SV001` (`studentId = 1`) cần hiển thị đồng thời:
1. Danh sách các bài tập (`id`, `title`)
2. Lịch sử nộp bài gần đây của sinh viên đó (`id`, `assignmentTitle`, `status`, `submittedAt`)

- **Với REST API**, client phải gửi **2 HTTP request riêng biệt** (hiện tượng **under-fetching**):
  1. `GET /api/assignments`
  2. `GET /api/students/1/submissions`
- **Với GraphQL**, client chỉ cần gửi **1 HTTP request duy nhất** đến `POST /graphql`:

```graphql
query {
  assignments {
    id
    title
  }
  studentSubmissions(studentId: 1) {
    id
    assignmentTitle
    status
    submittedAt
  }
}
```

Backend trả về đầy đủ cả hai nhóm dữ liệu trong cùng một JSON response duy nhất, giảm độ trễ mạng (round-trip) cho frontend.

---

## 5. Đánh giá lựa chọn công nghệ trong EduSubmit

### 5.1. Vì sao EduSubmit vẫn giữ REST API?

- **Thao tác ghi dữ liệu rõ ràng**: Nghiệp vụ nộp bài (`POST /api/assignments/{assignmentId}/submissions`) sử dụng chuẩn HTTP `201 Created` + header `Location`, validation trả `400 Bad Request` (`ValidationProblem`), tài nguyên không tồn tại trả `404 Not Found` — rất tường minh và chuẩn hóa.
- **Tương thích công cụ chuẩn**: Health check (`/health`), tài liệu OpenAPI (`/openapi/v1.json`) và các kịch bản tích hợp đơn giản hoạt động trực tiếp với mọi HTTP client mà không cần hiểu cú pháp GraphQL.
- **Bảo toàn kiến trúc đã kiểm thử**: Các API từ Tuần 1 đã ổn định, dễ bảo trì và có thể tận dụng HTTP caching cho các tài nguyên ít thay đổi như danh sách bài tập.

### 5.2. Vì sao tích hợp GraphQL bên cạnh REST?

- **Phục vụ truy vấn linh hoạt cho các màn hình tra cứu**: Giao diện sinh viên/giảng viên có thể chỉ lấy đúng trường cần thiết (ví dụ danh sách rút gọn) hoặc gộp nhiều truy vấn (`assignments`, `studentSubmissions`, `submissionById`) trong một lần gọi.
- **Tài liệu hóa Schema tự động**: Nitro IDE và SDL giúp lập trình viên frontend thấy ngay kiểu dữ liệu, trường nullable/non-null mà không sợ lệch tài liệu.

### 5.3. Khi nào nên dùng REST và khi nào dùng GraphQL?

- **Nên dùng REST khi**:
  - Xây dựng API CRUD đơn giản, cố định cấu trúc dữ liệu.
  - Cần tận dụng HTTP caching (CDN, browser cache), upload/download file nhị phân, webhook hoặc endpoint kiểm tra sức khỏe (`/health`).
  - Đội ngũ và hệ thống tích hợp ưu tiên sự đơn giản và chuẩn HTTP thuần.
- **Nên dùng GraphQL khi**:
  - Có nhiều loại client (web, mobile, admin) cần các tập trường khác nhau từ cùng một nguồn dữ liệu.
  - Dữ liệu có nhiều quan hệ lồng nhau và màn hình thường phải ghép nhiều nguồn dữ liệu trong một lần tải.
  - Cần giảm dung lượng payload và số lượng HTTP round-trip.

### 5.4. Tại sao không cần thay thế toàn bộ REST bằng GraphQL?

REST và GraphQL **không loại trừ nhau**. Thay thế toàn bộ REST bằng GraphQL sẽ làm tăng độ phức tạp không cần thiết cho các thao tác đơn giản (như health check, nộp bài CRUD chuẩn) và làm mất lợi thế HTTP caching tự nhiên của REST. Áp dụng mô hình **song song (hybrid)** — giữ REST cho các thao tác chuẩn và dùng GraphQL cho tầng truy vấn linh hoạt — là lựa chọn cân bằng, thực tế và dễ mở rộng trong kiến trúc hệ thống phân tán.

---

## 6. Hướng dẫn chạy và kiểm thử thực tế

### 6.1. Điều kiện môi trường

- .NET 10 SDK.
- Docker Desktop (WSL 2 backend, Linux containers) đang chạy.
- File `.env` tại thư mục gốc `EduSubmit` đã có biến `MSSQL_SA_PASSWORD` (sao chép từ `.env.example`, không commit `.env` lên Git).
- PowerShell 7 (`pwsh`) hoặc Windows PowerShell 5.1.

### 6.2. Khởi động SQL Server

Mở PowerShell tại thư mục gốc `D:\Projects\EduSubmit`:

```powershell
docker compose up -d sqlserver
docker compose ps
docker logs --tail 50 edusubmit-sqlserver
Test-NetConnection -ComputerName localhost -Port 1433
```

Đảm bảo container `edusubmit-sqlserver` có trạng thái `Up`, log có dòng `SQL Server is now ready for client connections` và `TcpTestSucceeded : True`.

> **Lưu ý xử lý lỗi timeout SQL Server (`Error Number: 258`):** Nếu gặp lỗi `The wait operation timed out` khi chạy `InitializeDatabaseAsync()` / `MigrateAsync()`, hãy kiểm tra Docker Desktop đã được mở chưa, container `edusubmit-sqlserver` đã `Up` chưa, cổng `1433` có mở trên `localhost` chưa, và chuỗi kết nối khi chạy trực tiếp trên Windows phải dùng `Server=localhost,1433` (không dùng `Server=sqlserver,1433` của mạng nội bộ Docker).

### 6.3. Thiết lập biến môi trường và chạy Submission API

Trong cùng cửa sổ PowerShell:

```powershell
$env:ConnectionStrings__EduSubmit = "Server=localhost,1433;Database=EduSubmitDb;User Id=sa;Password=THAY_BANG_MAT_KHAU_TRONG_FILE_ENV;TrustServerCertificate=True;Encrypt=False"
dotnet run --project .\src\EduSubmit.Submission.Api\EduSubmit.Submission.Api.csproj
```

Khi khởi động thành công, API lắng nghe tại `http://localhost:5001`:

- **REST API**:
  - `GET http://localhost:5001/health`
  - `GET http://localhost:5001/api/assignments`
  - `POST http://localhost:5001/api/assignments/{assignmentId}/submissions`
  - `GET http://localhost:5001/api/submissions/{submissionId}`
  - `GET http://localhost:5001/api/students/{studentId}/submissions`
  - `GET http://localhost:5001/openapi/v1.json`
- **GraphQL**:
  - Endpoint & Nitro IDE (Development): `http://localhost:5001/graphql`
  - Schema SDL: `http://localhost:5001/graphql?sdl`

### 6.4. Các truy vấn GraphQL đã triển khai

1. **`assignments`**: Lấy toàn bộ danh sách bài tập sắp xếp theo `Id` tăng dần.
2. **`assignmentById(id: Int!)`**: Lấy chi tiết bài tập theo `id` (trả `null` nếu không tồn tại).
3. **`submissionById(id: Int!)`**: Lấy chi tiết bài nộp theo `id` kèm `assignmentTitle` và `studentCode` (trả `null` nếu không tồn tại).
4. **`studentSubmissions(studentId: Int!)`**: Lấy danh sách bài nộp của sinh viên sắp xếp theo `submittedAt` giảm dần (trả `[]` nếu chưa có bài nộp hoặc sinh viên không tồn tại).

### 6.5. Ví dụ chạy kiểm thử tự động và thủ công

**Cách 1 – Chạy script kiểm thử tự động REST + GraphQL (khuyến nghị):**

```powershell
pwsh -NoProfile -File .\tests\GraphQLSmokeTest.ps1
```

**Cách 2 – Mở Nitro IDE trên trình duyệt:**

Truy cập `http://localhost:5001/graphql` và chạy các truy vấn trong `tests/graphql-requests.http`.

**Cách 3 – Gửi request bằng PowerShell:**

```powershell
$body = @{
    query = "query { assignments { id title dueDate } }"
} | ConvertTo-Json

Invoke-RestMethod `
    -Uri "http://localhost:5001/graphql" `
    -Method Post `
    -ContentType "application/json" `
    -Body $body
```

### 6.6. Kết quả kiểm thử thực tế

Đã thực hiện kiểm thử trực tiếp trên `http://localhost:5001` kết nối SQL Server thật (`edusubmit-sqlserver`, database `EduSubmitDb`, migration `20261122153955_InitialCreate`):

| Hạng mục kiểm thử | Kết quả thực tế |
|---|---|
| `GET /health` | HTTP `200 OK`, `status: "Healthy"` |
| REST `GET /api/assignments` | HTTP `200 OK`, trả về 3 bài tập mẫu từ SQL Server |
| REST `POST /api/assignments/1/submissions` | HTTP `201 Created` với dữ liệu hợp lệ; HTTP `400` với payload sai; HTTP `404` khi bài tập/sinh viên không tồn tại |
| REST `GET /api/submissions/{id}` & `GET /api/students/{studentId}/submissions` | HTTP `200 OK` với ID hợp lệ; HTTP `404` với ID không tồn tại (`999999`) |
| GraphQL `/graphql?sdl` & Nitro IDE (`GET /graphql`) | HTTP `200 OK`, schema công bố đầy đủ 4 query, Nitro IDE tải thành công |
| GraphQL `assignments` (đầy đủ & chọn lọc `id, title`) | HTTP `200 OK`, không có `errors`, khớp 100% số lượng và nội dung với REST; truy vấn chọn lọc chỉ trả đúng 2 trường `id`, `title` |
| GraphQL `assignmentById` (`id: 1` & `id: 999999`) | `id: 1` trả đúng `"Bai tap C# co ban"`; `id: 999999` trả `null`, không lỗi |
| GraphQL `submissionById` (ID thật & `id: 999999`) | Khớp từng trường (10/10 trường) với REST `GET /api/submissions/{id}`; `id: 999999` trả `null` |
| GraphQL `studentSubmissions` (`studentId: 1` & `studentId: 999999`) | Khớp số lượng và dữ liệu với REST, sắp xếp đúng `submittedAt` giảm dần (bài mới nhất đứng đầu); `studentId: 999999` trả `[]` |
| GraphQL truy vấn gộp (`assignments` + `studentSubmissions`) | HTTP `200 OK`, không có `errors`, thực thi an toàn trong 1 request duy nhất |
| GraphQL truy vấn sai trường (`nonExistentField`) | Trả về mảng `errors` chuẩn GraphQL (`HTTP 400`), server không bị crash |
