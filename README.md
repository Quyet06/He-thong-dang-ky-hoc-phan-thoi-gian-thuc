# Hệ thống đăng ký học phần thời gian thực (Đề tài 02)

> **Trạng thái hiện tại:** Đã hoàn thiện đến **Buổi 4** (Chương 1–4: Client–Server HTTP, RESTful API, giao tiếp thời gian thực với SignalR, và truy vấn linh hoạt với GraphQL).

## 1. Cấu trúc solution hiện tại

```text
CourseRegistrationSystem.slnx
src/
  Registration.Api/        # ASP.NET Core Minimal API (.NET 10) + SignalR Hub + GraphQL (HotChocolate)
    GraphQL/               # Query, Type Extensions & DataLoaders (tránh N+1)
    Hubs/                  # SignalR Hub (/hubs/courses)
    Models/                # DTO & event contracts
    Services/              # CourseRegistrationStore (thread-safe in-memory)
  Student.Client/          # Console Client gọi REST API, nhận SignalR & truy vấn GraphQL
```

## 2. Chức năng đã triển khai (đến Buổi 4)

### REST API (`Registration.Api`)
- `GET /` : Kiểm tra trạng thái dịch vụ, SignalR hub và GraphQL endpoint.
- `GET /courses` : Tra cứu danh sách lớp học phần và số chỗ còn lại.
- `GET /courses/{id}` : Tra cứu chi tiết một lớp học phần.
- `POST /registrations` : Đăng ký lớp học phần (`400 BadRequest`, `404 NotFound`, `409 Conflict` khi trùng hoặc hết chỗ, `201 Created` khi thành công).
- `DELETE /registrations/{id}` : Hủy đăng ký và hoàn trả chỗ về lớp học phần.
- `GET /students/{studentId}/registrations` : Tra cứu danh sách học phần đã đăng ký của sinh viên.

### SignalR Hub (`/hubs/courses`)
- `WatchAllCourses()` / `UnwatchAllCourses()` : Đăng ký/hủy nhận thông báo cập nhật chỗ cho tất cả lớp học phần (`courses:all`).
- `WatchCourse(courseId)` / `UnwatchCourse(courseId)` : Theo dõi riêng một lớp (`course:{courseId}`).
- Server đẩy sự kiện `CourseCapacityUpdated` mỗi khi đăng ký hoặc hủy đăng ký thành công (không gửi trùng nếu client tham gia cả hai nhóm).

### GraphQL (`/graphql` — Chương 4)
- Giữ **REST** cho các thao tác nghiệp vụ cốt lõi (tạo/hủy đăng ký, đọc tài nguyên chuẩn), kết hợp **GraphQL** (`POST /graphql`) cho truy vấn linh hoạt theo nhu cầu màn hình (tránh *over-fetching* và *under-fetching*):
  - `courses(onlyOpen, hasAvailableSeats)` : Lọc và chọn đúng các trường cần hiển thị.
  - `course(id)` : Truy vấn lồng chi tiết lớp kèm `registrations(activeOnly)` và thông tin `student`.
  - `studentRegistrations(studentId, activeOnly)` : Tra cứu đăng ký kèm `course` và `student`.
  - `dashboardSummary` : Thống kê tổng hợp lớp học phần và số chỗ toàn hệ thống.
- Dùng `BatchDataLoader` (`RegistrationsByCourseDataLoader`, `StudentByIdDataLoader`, `CourseByIdDataLoader`) để gom truy vấn, giải quyết vấn đề N+1.
- Khi chạy API, có thể mở `http://localhost:5000/graphql` trên trình duyệt để thử nghiệm trực tiếp bằng giao diện Nitro/GraphQL IDE.

## 3. Hướng dẫn build & chạy thử

### Build solution
```bash
dotnet build CourseRegistrationSystem.slnx
```

### Chạy API (Terminal 1)
```bash
dotnet run --project src/Registration.Api --urls http://localhost:5000
```

### Chạy Client chế độ demo tự động (REST + SignalR + GraphQL) (Terminal 2)
```bash
dotnet run --project src/Student.Client -- http://localhost:5000 SV001
```

### Chạy nhiều Client tương tác để xem cập nhật SignalR thời gian thực & truy vấn GraphQL
```bash
dotnet run --project src/Student.Client -- http://localhost:5000 SV001 --interactive
dotnet run --project src/Student.Client -- http://localhost:5000 SV002 --interactive
```
