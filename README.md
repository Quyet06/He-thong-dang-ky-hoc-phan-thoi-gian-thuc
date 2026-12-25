# Hệ thống đăng ký học phần thời gian thực (Đề tài 02)

> **Trạng thái hiện tại:** Đã hoàn thiện đến **Buổi 7** (Chương 1–7: Client–Server HTTP, RESTful API, SignalR, GraphQL, gRPC + SQLite DB, và kiến trúc hướng sự kiện Pub/Sub với RabbitMQ Topic Exchange, `Notification.Service` và `Audit.Worker`).

## 1. Kiến trúc hệ thống (đến Buổi 7)

```text
Student.Client ──(REST / GraphQL)──> Registration.Api ──(gRPC HTTP/2)──> CourseCapacity.GrpcService ──> SQLite DB (Capacity)
       ^                                    │
       │ SignalR (/hubs/courses)            │ Topic Exchange: registration.events (registration.created / registration.cancelled)
       │                                    ▼
       └──── Notification.Service <── RabbitMQ ──> Audit.Worker ──> SQLite DB (AuditLogs)
              (queue: registration.notifications.events)   (queue: registration.audit.events)
```

```text
CourseRegistrationSystem.slnx
src/
  Registration.Contracts/      # Hợp đồng exchange, routing key, version, event & notification payload
  CourseCapacity.GrpcService/  # Dịch vụ gRPC nội bộ + SQLite DB (giữ/trả chỗ nguyên tử, Server Streaming)
    Data/                      # CourseCapacityRepository (BEGIN IMMEDIATE + unique active index)
    Protos/                    # course_capacity.proto
    Services/                  # CourseCapacityGrpcService
  Registration.Api/            # ASP.NET Core Minimal API + GraphQL + gRPC Client + RabbitMQ Topic Publisher
    GraphQL/                   # Query, Type Extensions & DataLoaders gọi gRPC theo lô
    Models/                    # DTO hợp đồng REST/GraphQL
    Services/                  # CourseCapacityGateway, GrpcErrorMapper, RabbitMqEventPublisher
  Notification.Service/        # RabbitMQ Topic Subscriber + SignalR Hub + fallback query API
    Hubs/                      # CourseCapacityHub (/hubs/courses) & CourseWatcherRegistry
    Services/                  # NotificationStore (idempotency theo EventId + chống ghi đè out-of-order)
    Workers/                   # RegistrationEventSubscriberWorker (autoAck: false, ACK sau khi push SignalR)
  Audit.Worker/                # Worker Service (.NET BackgroundService) subscribe Topic Exchange & lưu SQLite
    Data/                      # AuditRepository (INSERT OR IGNORE theo EventId + cột Version)
    Workers/                   # AuditConsumerWorker (autoAck: false, BasicAckAsync / BasicNackAsync)
  Student.Client/              # Console Client (REST/GraphQL tới Registration.Api, SignalR tới Notification.Service)
tests/
  CourseRegistration.Tests/    # Bộ test xUnit (concurrency SQLite, gRPC errors, Topic routing, NotificationStore, AuditRepository)
```

## 2. Cơ chế giao tiếp theo từng ranh giới (đến Buổi 7)

| Ranh giới | MEP & Công nghệ | Chi tiết chính |
| :--- | :--- | :--- |
| `Student.Client` → `Registration.Api` | Request–Response (REST / GraphQL) | 5 endpoint REST bắt buộc + `/courses/{id}/availability` + `/courses/{id}/registrations` + `/graphql` |
| `Registration.Api` → `CourseCapacity.GrpcService` | Request–Response & Server Streaming (gRPC HTTP/2) | Hợp đồng `course_capacity.proto`, deadline cấu hình, transaction `BEGIN IMMEDIATE` trên SQLite |
| `Registration.Api` → `RabbitMQ` | Publish–Subscribe (`ExchangeType.Topic`) | Exchange bền vững `registration.events`, routing key `registration.created` / `registration.cancelled`, event có `EventId` & `Version` (`1.0`) |
| `RabbitMQ` → `Notification.Service` & `Audit.Worker` | Fan-out theo topic (`registration.*`) | Mỗi subscriber sở hữu durable queue riêng (`registration.notifications.events` & `registration.audit.events`), không tranh giành message |
| `Notification.Service` → `Student.Client` | Server Push (SignalR) + Fallback REST | Hub `/hubs/courses` (`courses:all`, `course:{id}`, không gửi trùng); `GET /notifications/courses` & `/notifications/courses/{courseId}` để đồng bộ khi mất kết nối |

## 3. Chức năng từng service

### `CourseCapacity.GrpcService` (`http://localhost:5101`, HTTP/2)
- `GetCourses`, `GetCourse`, `CheckAvailability`, `ReserveSeat`, `ReleaseSeat`, `GetStudentRegistrations`, `GetRegistrationsByCourseIds`, `StreamCourseRegistrations`, `GetStudentsByIds`, `GetDashboardSummary`.
- SQLite DB: `ConnectionStrings:CourseDb` (mặc định `course_capacity.db`).

### `Registration.Api` (`http://localhost:5000`)
- Đã tách hẳn SignalR sang `Notification.Service`; chỉ tập trung REST, GraphQL, gọi gRPC và phát sự kiện lên `registration.events`.
- **REST API:** `GET /`, `GET /courses`, `GET /courses/{id}`, `GET /courses/{id}/availability?studentId=...`, `GET /courses/{id}/registrations?activeOnly=...`, `POST /registrations`, `DELETE /registrations/{id}`, `GET /students/{studentId}/registrations`.
- **GraphQL:** `POST /graphql` (gồm `BatchDataLoader` chống N+1).

### `Notification.Service` (`http://localhost:5200`)
- Subscribe exchange `registration.events` bằng queue bền vững riêng `registration.notifications.events` với pattern cấu hình `RabbitMq:BindingPattern` (mặc định `registration.*`).
- Kiểm tra idempotent bằng `EventId`, lưu snapshot mới nhất theo `OccurredAt` (bỏ qua event cũ đến muộn), đẩy `CourseCapacityUpdated` qua SignalR rồi mới gọi `BasicAckAsync`.
- Cung cấp fallback query: `GET /`, `GET /notifications/courses`, `GET /notifications/courses/{courseId}`.

### `Audit.Worker` (`BackgroundService`)
- Subscribe exchange `registration.events` bằng queue bền vững riêng `registration.audit.events` với pattern `RabbitMq:BindingPattern` (mặc định `registration.*`).
- Lưu lịch sử vào bảng `AuditLogs` (SQLite, `ConnectionStrings:AuditDb`, mặc định `audit_history.db`) theo cơ chế idempotent (`EventId` PRIMARY KEY), tự bổ sung cột `Version` cho DB cũ.

## 4. Hướng dẫn build, test & chạy thử

### Build & chạy bộ kiểm thử tự động
```bash
dotnet build CourseRegistrationSystem.slnx
dotnet test CourseRegistrationSystem.slnx
```

### Khởi động RabbitMQ (Docker)
```bash
docker run --name course-rabbitmq --rm -p 5672:5672 -p 15672:15672 rabbitmq:3-management
```
*(Giao diện quản trị RabbitMQ tại `http://localhost:15672`, tài khoản mặc định `guest` / `guest`.)*

### Chạy đầy đủ các tiến trình (mở các terminal riêng)
```bash
# Terminal 1: Course Capacity gRPC Service + SQLite
dotnet run --project src/CourseCapacity.GrpcService --urls http://localhost:5101

# Terminal 2: Registration API (REST + GraphQL + gRPC Client + RabbitMQ Topic Publisher)
dotnet run --project src/Registration.Api --urls http://localhost:5000

# Terminal 3: Notification Service (RabbitMQ Topic Subscriber + SignalR Hub)
dotnet run --project src/Notification.Service --urls http://localhost:5200

# Terminal 4: Audit Worker (RabbitMQ Topic Subscriber -> SQLite AuditLogs)
dotnet run --project src/Audit.Worker

# Terminal 5: Student Client (Demo tự động; thêm --interactive để thao tác thủ công)
dotnet run --project src/Student.Client -- http://localhost:5000 http://localhost:5200 SV001
```

### Kịch bản kiểm chứng Pub/Sub & phục hồi khi subscriber tạm dừng
1. Chạy đủ 5 tiến trình trên và quan sát cả `Notification.Service` lẫn `Audit.Worker` đều nhận cùng sự kiện `RegistrationCreated` / `RegistrationCancelled`.
2. Tắt `Notification.Service` (`Ctrl+C`), sau đó gửi `POST /registrations` mới qua `Registration.Api` hoặc `Student.Client` → API vẫn trả `201 Created` và `Audit.Worker` vẫn ghi log ngay.
3. Khởi động lại `Notification.Service` → service tự tiêu thụ bù sự kiện nằm trong durable queue `registration.notifications.events`, kiểm chứng tại `GET http://localhost:5200/notifications/courses/1`.
