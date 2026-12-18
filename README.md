# Hệ thống đăng ký học phần thời gian thực (Đề tài 02)

> **Trạng thái hiện tại:** Đã hoàn thiện đến **Buổi 6** (Chương 1–6: Client–Server HTTP, RESTful API, SignalR, GraphQL, gRPC + SQLite DB, và xử lý bất đồng bộ qua hàng đợi RabbitMQ với `Audit.Worker`).

## 1. Kiến trúc hiện tại (đến Buổi 6)

```text
Student.Client ──(REST / GraphQL / SignalR)──> Registration.Api ──(gRPC HTTP/2)──> CourseCapacity.GrpcService ──> SQLite DB (Capacity)
                                                      │
                                                      └──(RabbitMQ: registration.audit.events)──> Audit.Worker ──> SQLite DB (AuditLogs)
```

```text
CourseRegistrationSystem.slnx
src/
  Registration.Contracts/      # Hợp đồng thông điệp dùng chung (MessagingNames, RegistrationEventMessage)
  CourseCapacity.GrpcService/  # Dịch vụ gRPC nội bộ + SQLite DB (giữ/trả chỗ nguyên tử, Server Streaming)
    Data/                      # CourseCapacityRepository (BEGIN IMMEDIATE + unique active index)
    Protos/                    # course_capacity.proto
    Services/                  # CourseCapacityGrpcService
  Registration.Api/            # ASP.NET Core Minimal API + SignalR + GraphQL + gRPC Client + RabbitMQ Producer
    GraphQL/                   # Query, Type Extensions & DataLoaders gọi gRPC theo lô
    Hubs/                      # SignalR Hub (/hubs/courses)
    Models/                    # DTO & event contracts
    Services/                  # CourseCapacityGateway, GrpcErrorMapper, RabbitMqQueuePublisher
  Audit.Worker/                # Worker Service (.NET BackgroundService) tiêu thụ hàng đợi RabbitMQ
    Data/                      # AuditRepository (INSERT OR IGNORE chống trùng lặp theo EventId)
    Workers/                   # AuditConsumerWorker (autoAck: false, BasicAckAsync / BasicNackAsync)
  Student.Client/              # Console Client gọi REST, nhận SignalR & truy vấn GraphQL
tests/
  CourseRegistration.Tests/    # Bộ test xUnit (concurrency SQLite, GrpcErrorMapper, AuditRepository)
```

## 2. Chức năng đã triển khai (đến Buổi 6)

### `CourseCapacity.GrpcService` (`http://localhost:5101`, HTTP/2)
- Hợp đồng `Protos/course_capacity.proto`: `GetCourses`, `GetCourse`, `CheckAvailability`, `ReserveSeat`, `ReleaseSeat`, `GetStudentRegistrations`, `GetRegistrationsByCourseIds`, `StreamCourseRegistrations` (Server Streaming RPC), `GetStudentsByIds`, `GetDashboardSummary`.
- Lưu trữ bền vững bằng SQLite (`ConnectionStrings:CourseDb`, mặc định `course_capacity.db`).

### `Registration.Api` (`http://localhost:5000`)
- **REST API:**
  - `GET /` : Trạng thái dịch vụ.
  - `GET /courses` & `GET /courses/{id}` : Tra cứu lớp học phần và số chỗ còn lại.
  - `GET /courses/{id}/availability?studentId=...` : Kiểm tra điều kiện đăng ký qua gRPC `CheckAvailability`.
  - `GET /courses/{id}/registrations?activeOnly=...` : Đọc danh sách đăng ký của lớp qua gRPC Server Streaming `StreamCourseRegistrations`.
  - `POST /registrations` : Giữ chỗ qua gRPC `ReserveSeat`, phát sự kiện `RegistrationCreated` vào RabbitMQ và đẩy cập nhật SignalR.
  - `DELETE /registrations/{id}` : Trả chỗ qua gRPC `ReleaseSeat`, phát sự kiện `RegistrationCancelled` vào RabbitMQ và đẩy cập nhật SignalR.
  - `GET /students/{studentId}/registrations` : Tra cứu học phần đã đăng ký của sinh viên.
- **RabbitMQ Producer (`RabbitMqQueuePublisher`):** Sử dụng `IConnection` singleton (`AutomaticRecoveryEnabled = true`), khai báo durable queue `registration.audit.events` và gửi message với `Persistent = true`.
- **SignalR (`/hubs/courses`):** Đẩy `CourseCapacityUpdated` thời gian thực (không gửi trùng khi client theo dõi cả `AllCourses` và lớp cụ thể).
- **GraphQL (`/graphql`):** Truy vấn linh hoạt kèm `BatchDataLoader` chống N+1.

### `Audit.Worker` (`BackgroundService` + SQLite)
- Lắng nghe hàng đợi bền vững `registration.audit.events` với `autoAck: false`.
- Lưu lịch sử thay đổi đăng ký/hủy vào `AuditLogs` (`ConnectionStrings:AuditDb`, mặc định `audit_history.db`) theo cơ chế idempotent (`EventId` làm khóa chính).
- Chỉ gọi `BasicAckAsync` sau khi ghi DB thành công; trả `BasicNackAsync(requeue: false)` nếu thông điệp hỏng JSON và `BasicNackAsync(requeue: true)` nếu lỗi tạm thời.

## 3. Hướng dẫn build, test & chạy thử

### Build & chạy bộ kiểm thử tự động
```bash
dotnet build CourseRegistrationSystem.slnx
dotnet test CourseRegistrationSystem.slnx
```

### Khởi động RabbitMQ (Docker)
```bash
docker run --name course-rabbitmq --rm -p 5672:5672 -p 15672:15672 rabbitmq:3-management
```
*(Quản trị RabbitMQ UI tại `http://localhost:15672`, tài khoản mặc định `guest` / `guest`.)*

### Chạy các thành phần (mở các terminal riêng)
```bash
# Terminal 1: gRPC Service + SQLite
dotnet run --project src/CourseCapacity.GrpcService --urls http://localhost:5101

# Terminal 2: Registration API (REST + SignalR + GraphQL + RabbitMQ Producer)
dotnet run --project src/Registration.Api --urls http://localhost:5000

# Terminal 3: Audit Worker (Consumer RabbitMQ -> SQLite AuditLogs)
dotnet run --project src/Audit.Worker

# Terminal 4: Student Client (Demo tự động hoặc thêm --interactive)
dotnet run --project src/Student.Client -- http://localhost:5000 SV001
```
