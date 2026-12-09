# Hệ thống đăng ký học phần thời gian thực (Đề tài 02)

> **Trạng thái hiện tại:** Đã hoàn thiện đến **Buổi 5** (Chương 1–5: Client–Server HTTP, RESTful API, SignalR, GraphQL và giao tiếp dịch vụ–dịch vụ bằng gRPC kết hợp SQLite Database).

## 1. Kiến trúc hiện tại (đến Buổi 5)

```text
Student Client ──(REST / GraphQL / SignalR)──> Registration.Api ──(gRPC HTTP/2)──> CourseCapacity.GrpcService ──> SQLite DB
```

```text
CourseRegistrationSystem.slnx
src/
  CourseCapacity.GrpcService/  # Dịch vụ gRPC nội bộ + SQLite DB (quản lý sức chứa & giữ/trả chỗ nguyên tử)
    Data/                      # CourseCapacityRepository (BEGIN IMMEDIATE transaction + unique active index)
    Protos/                    # Hợp đồng course_capacity.proto
    Services/                  # CourseCapacityGrpcService
  Registration.Api/            # ASP.NET Core Minimal API + SignalR Hub + GraphQL (gRPC Client)
    GraphQL/                   # Query, Type Extensions & DataLoaders gọi qua gRPC
    Hubs/                      # SignalR Hub (/hubs/courses)
    Models/                    # DTO & event contracts
    Services/                  # CourseCapacityGateway & GrpcErrorMapper (deadline + xử lý RpcException)
  Student.Client/              # Console Client gọi REST API, nhận SignalR & truy vấn GraphQL
```

## 2. Chức năng đã triển khai (đến Buổi 5)

### `CourseCapacity.GrpcService` (`http://localhost:5101`, HTTP/2)
- Định nghĩa hợp đồng dùng chung trong `Protos/course_capacity.proto`:
  - `GetCourses`, `GetCourse`
  - `CheckAvailability` (kiểm tra còn chỗ và chưa đăng ký trùng)
  - `ReserveSeat` (giữ chỗ & tạo đăng ký nguyên tử trong SQLite transaction)
  - `ReleaseSeat` (trả chỗ & hủy đăng ký nguyên tử)
  - `GetStudentRegistrations`, `GetRegistrationsByCourseIds`, `GetStudentsByIds`, `GetDashboardSummary`
- Lưu trữ bền vững bằng **SQLite** (`ConnectionStrings:CourseDb`, mặc định `course_capacity.db`), tự tạo bảng, ràng buộc `UNIQUE` cho đăng ký `Active` và seed dữ liệu mẫu khi khởi chạy lần đầu.

### `Registration.Api` (`http://localhost:5000`)
- Không còn giữ trạng thái trong bộ nhớ; mọi thao tác đọc/giữ/trả chỗ gọi sang `CourseCapacity.GrpcService` thông qua `GrpcChannel` singleton và deadline cấu hình (`Services:CourseCapacityGrpcUrl`, `Services:GrpcDeadlineSeconds`).
- **REST API:**
  - `GET /` : Kiểm tra trạng thái dịch vụ và các endpoint.
  - `GET /courses` & `GET /courses/{id}` : Tra cứu lớp học phần và số chỗ còn lại.
  - `GET /courses/{id}/availability?studentId=...` : Kiểm tra điều kiện đăng ký qua gRPC `CheckAvailability`.
  - `POST /registrations` : Giữ chỗ qua gRPC `ReserveSeat` (`400`, `404`, `409 DUPLICATE_REGISTRATION / COURSE_FULL`, `503` nếu dịch vụ gRPC tạm ngừng, `201 Created` khi thành công).
  - `DELETE /registrations/{id}` : Trả chỗ qua gRPC `ReleaseSeat`.
  - `GET /students/{studentId}/registrations` : Tra cứu danh sách học phần đã đăng ký của sinh viên.
- **SignalR Hub (`/hubs/courses`):** Đẩy `CourseCapacityUpdated` thời gian thực khi đăng ký/hủy thành công.
- **GraphQL (`/graphql`):** Truy vấn linh hoạt (`courses`, `course`, `studentRegistrations`, `dashboardSummary`) với `BatchDataLoader` gọi gRPC theo lô.

## 3. Hướng dẫn build & chạy thử

### Build solution
```bash
dotnet build CourseRegistrationSystem.slnx
```

### Chạy dịch vụ gRPC nội bộ (Terminal 1)
```bash
dotnet run --project src/CourseCapacity.GrpcService --urls http://localhost:5101
```

### Chạy Registration API (Terminal 2)
```bash
dotnet run --project src/Registration.Api --urls http://localhost:5000
```

### Chạy Student Client chế độ demo tự động (Terminal 3)
```bash
dotnet run --project src/Student.Client -- http://localhost:5000 SV001
```

### Chạy nhiều Client tương tác để xem cập nhật SignalR thời gian thực & truy vấn GraphQL
```bash
dotnet run --project src/Student.Client -- http://localhost:5000 SV001 --interactive
dotnet run --project src/Student.Client -- http://localhost:5000 SV002 --interactive
```
