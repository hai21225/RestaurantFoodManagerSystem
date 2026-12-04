# Tài liệu thay đổi Backend dành cho Frontend

> Cập nhật 13/10/2026: tài liệu dưới đây mô tả các thay đổi trước khi hoàn tác.
> Backend đã trở về commit `a7fb540` của nhánh `dong`, chỉ giữ cấu hình CORS để Frontend gọi API.
> Giao diện và code gọi API trong `frontend/` giữ nguyên; database chưa được hoàn tác.
> Các API mới mô tả bên dưới có thể không còn tồn tại trong Backend hiện tại.
> Xem [báo cáo hoàn tác](E:/quanliduan1111/hkdn/_codex_backups/RestaurantFoodManagerSystem-backend-20261013-214258/README.md) và bản sao lưu trước khi dùng tài liệu này để tích hợp.

## 1. Mục đích tài liệu

Tài liệu này tổng hợp các thay đổi nằm **ngoài thư mục `frontend/`** để người làm Frontend biết:

- Backend local đang khác bản trên GitHub ở đâu.
- API nào đã được thêm hoặc đổi dữ liệu.
- Frontend cần gửi request và đọc response như thế nào.
- Database đã thay đổi cấu trúc gì.
- Những giới hạn và rủi ro nào hiện chưa được Backend xử lý hoàn chỉnh.

Tài liệu chỉ mô tả trạng thái code tại thời điểm kiểm tra. Không phải toàn bộ thay đổi đã được commit lên GitHub.

## 2. Mốc so sánh Git

| Nội dung | Giá trị |
| --- | --- |
| Ngày kiểm tra | 01/10/2026 |
| Nhánh local | `dong` |
| Nhánh GitHub so sánh | `origin/dong` |
| Commit local | `a7fb5400b7b5983a270559f049faaa9f36106de8` |
| Commit `origin/dong` | `a7fb5400b7b5983a270559f049faaa9f36106de8` |
| Tình trạng | Local và GitHub cùng commit, nhưng local có nhiều thay đổi chưa commit |
| Số file Backend đã sửa | 29 file |
| Số file Backend mới chưa được Git theo dõi | 11 file |

Điều này có nghĩa là code đang chạy trên máy local có nhiều chức năng Backend mới, nhưng các chức năng đó **chưa tồn tại trên nhánh `dong` của GitHub**.

## 3. Tóm tắt thay đổi lớn

Backend local đã bổ sung hoặc điều chỉnh các nhóm chức năng sau:

1. Tạo tài khoản Admin đầu tiên.
2. Tạo và đọc danh sách tài khoản nhân viên.
3. Trả danh sách vai trò khi đăng nhập.
4. Cho phép đăng nhập bằng tên đăng nhập hoặc email.
5. Thêm đơn vị bán cho món ăn.
6. Tạm giới hạn món chỉ bán theo phần.
7. Chuẩn hóa kích cỡ món thành `Nhỏ`, `Vừa`, `Lớn`.
8. Chuyển số lượng món trong đơn từ số nguyên sang `decimal(18,3)` để chuẩn bị hỗ trợ bán theo khối lượng.
9. Trả chi tiết món, kích cỡ và đơn vị trong đơn hàng và phiếu bếp.
10. Thêm danh sách, tạo, sửa, ngừng sử dụng và khôi phục công thức.
11. Kiểm tra công thức và tồn kho khi tạo đơn.
12. Thêm ngừng bán và khôi phục món ăn.
13. Không cho ngừng sử dụng bàn đang có đơn chưa hoàn tất.
14. Cho phép Frontend tại `http://localhost:5500` gọi Backend.
15. Đổi chuỗi kết nối SQL Server sang instance local `\.\SQLEXPRESS`.

## 4. Danh sách file Backend đã sửa

### 4.1. DTO request

| File | Thay đổi | Ảnh hưởng tới Frontend |
| --- | --- | --- |
| `Application/DTO/Requests/Food/CreateFoodRequest.cs` | Thêm `saleUnit`, bắt buộc, tối đa 20 ký tự | Khi tạo món phải gửi `saleUnit`; hiện chỉ chấp nhận `portion` |
| `Application/DTO/Requests/Food/UpdateFoodRequest.cs` | Thêm `saleUnit`, bắt buộc, tối đa 20 ký tự | Khi sửa món phải gửi lại `saleUnit` |
| `Application/DTO/Requests/Management/ManagementRequests.cs` | Thêm giới hạn độ dài cho nguyên liệu và công thức | Frontend cần giới hạn tên nguyên liệu 150 ký tự, đơn vị 20 ký tự, tên công thức 150 ký tự, phiên bản 50 ký tự |
| `Application/DTO/Requests/Order/OrderRequests.cs` | `quantity` đổi từ `int` sang `decimal`, tối thiểu `0.001` | Cấu trúc đã sẵn sàng cho số lượng thập phân, nhưng hiện món vẫn chỉ cho phép số nguyên |

### 4.2. DTO response

| File | Thay đổi | Ảnh hưởng tới Frontend |
| --- | --- | --- |
| `Application/DTO/Responses/Auth/LoginResponse.cs` | Thêm `roles: string[]` | Sau đăng nhập Frontend có thể đọc vai trò người dùng |
| `Application/DTO/Responses/Food/FoodResponse.cs` | Thêm `saleUnit` và `allowsFractionalQuantity` | Màn quản lý món có thể biết món bán theo đơn vị nào và có cho nhập số lẻ hay không |
| `Application/DTO/Responses/Management/RecipeResponse.cs` | Thêm `foodId`, `foodName`, `sizeName`; thêm `RecipeSummaryResponse` | Màn công thức không cần tự ghép tên món/kích cỡ từ nhiều request |

### 4.3. Service món ăn

| File | Thay đổi | Ảnh hưởng tới Frontend |
| --- | --- | --- |
| `Application/Services/Food/FoodService.cs` | Kiểm tra đơn vị bán; lưu `saleUnit`; thêm khôi phục/ngừng sử dụng món; response có đơn vị hiệu lực | Màn món ăn có thể xóa mềm và khôi phục món |
| `Application/Services/Food/FoodSizeService.cs` | Chỉ nhận và chuẩn hóa `Nhỏ`, `Vừa`, `Lớn` | Không gửi tên kích cỡ tự do khác ba giá trị này |
| `Application/Services/Food/MenuService.cs` | Menu trả `saleUnit`, `allowsFractionalQuantity`; lọc và sắp xếp kích cỡ | Màn Đặt món lấy trực tiếp danh sách kích cỡ đã sắp xếp |

### 4.4. Service đơn hàng, bếp và công thức

| File | Thay đổi | Ảnh hưởng tới Frontend |
| --- | --- | --- |
| `Application/Services/OrderService.cs` | GET đơn trả chi tiết dòng món; kiểm tra món/kích cỡ; kiểm tra công thức; kiểm tra tồn kho; hỗ trợ quantity decimal | Đặt món phải gửi đúng `sizeId`; món chưa có công thức hoặc thiếu tồn kho sẽ không tạo được đơn |
| `Application/Services/KitchenService.cs` | Phiếu bếp trả tên món, tên kích cỡ, đơn vị, số lượng và ghi chú | Màn Bếp không còn phải tự tìm tên món từ `orderItemId` |
| `Application/Services/ManagementService.cs` | Kiểm tra nguyên liệu; tạo inventory cùng transaction; bổ sung CRUD công thức | Màn Công thức có API danh sách, chi tiết, tạo, sửa, tắt và bật lại |
| `Application/Services/RecipeService.cs` | Bổ sung wrapper cho danh sách có inactive, sửa và bật/tắt công thức | Frontend gọi qua các endpoint mới của `ManagementController` |

### 4.5. Service bàn và người dùng

| File | Thay đổi | Ảnh hưởng tới Frontend |
| --- | --- | --- |
| `Application/Services/Restaurant/RestaurantTableService.cs` | Không cho xóa/ngừng sử dụng bàn có đơn đang hoạt động | Frontend cần hiển thị lỗi HTTP 409 thay vì giả định thao tác luôn thành công |
| `Application/Services/User/UserService.cs` | Tìm tài khoản bằng username hoặc email | Ô đăng nhập có thể nhập một trong hai |

### 4.6. Controller

| File | Thay đổi | Ảnh hưởng tới Frontend |
| --- | --- | --- |
| `Controllers/FoodController/FoodsController.cs` | Thêm `PATCH /api/foods/{id}/active` | Khôi phục hoặc ngừng sử dụng món bằng `isActive` |
| `Controllers/ManagementController.cs` | Bổ sung API công thức; đổi response phiếu bếp; xử lý lỗi nguyên liệu | Màn quản trị cần xử lý cả HTTP 400 và 409 |
| `Controllers/RestaurantTableController/RestaurantTablesController.cs` | DELETE/maintenance trả 409 khi bàn có đơn | Màn bàn phải hiển thị thông báo từ Backend |
| `Controllers/UserController/AuthController.cs` | Login trả thêm danh sách vai trò | Lưu `roles` cùng thông tin tài khoản sau đăng nhập |
| `Controllers/UserController/UsersController.cs` | Thêm danh sách nhân viên và tạo nhân viên | Màn Nhân viên đã có nguồn dữ liệu thật |

### 4.7. Entity, DbContext và migration

| File | Thay đổi | Ảnh hưởng |
| --- | --- | --- |
| `Domain/AppDbContext/AppDbContext.cs` | Thêm cấu hình cột `Food.SaleUnit`; đổi precision số lượng đơn và phiếu bếp thành `(18,3)` | Database phải áp dụng migration mới |
| `Domain/Entity/Food/Food.cs` | Thêm thuộc tính `SaleUnit` | Mỗi món có đơn vị bán |
| `Domain/Entity/Kitchen/KitchenOrderItem.cs` | `Quanlity` đổi từ `int` thành `decimal` | Phiếu bếp có thể chứa số lượng thập phân trong tương lai |
| `Domain/Entity/Order/OrderItem.cs` | `Quanlity` đổi từ `int` thành `decimal` | Đơn hàng có thể chứa số lượng thập phân trong tương lai |
| `Migrations/AppDbContextModelSnapshot.cs` | Cập nhật snapshot theo schema mới | EF Core nhận biết schema hiện tại |

Lưu ý: tên thuộc tính trong entity hiện vẫn viết là `Quanlity`, nhưng DTO trả cho Frontend dùng tên đúng là `quantity`.

### 4.8. Cấu hình ứng dụng

| File | Thay đổi | Ảnh hưởng |
| --- | --- | --- |
| `Program.cs` | Thêm CORS cho `http://localhost:5500`; đăng ký `AccountProvisioningService` | Frontend Live Server cổng 5500 gọi được API local |
| `RestaurantFoodManagerSystem.csproj` | Thêm `UserSecretsId` | Có thể chuyển connection string local sang User Secrets sau này |
| `appsettings.json` | Đổi server từ `HAI2\SQLEXPRESS` thành `.\SQLEXPRESS` | Chạy được SQL Express trên máy local nhưng chưa phải cấu hình triển khai thật |

## 5. Danh sách file Backend mới chưa được Git theo dõi

Các file sau đang có trạng thái `untracked`. Đây đều là file source cần thiết, không phải file build:

| File mới | Mục đích |
| --- | --- |
| `Application/DTO/Requests/Food/UpdateFoodActiveRequest.cs` | Body cho API bật/tắt món |
| `Application/DTO/Requests/User/AccountProvisioningRequests.cs` | Request tạo Admin đầu tiên và tạo nhân viên |
| `Application/DTO/Responses/Kitchen/KitchenOrderItemResponse.cs` | Response chi tiết món cho Bếp |
| `Application/DTO/Responses/Order/OrderDetailsResponse.cs` | Response chi tiết đơn hàng |
| `Application/DTO/Responses/User/EmployeeResponse.cs` | Response thông tin nhân viên và vai trò |
| `Application/Services/User/AccountProvisioningService.cs` | Logic tạo Admin đầu tiên và nhân viên |
| `Controllers/UserController/SetupController.cs` | API trạng thái thiết lập và tạo Admin đầu tiên |
| `Domain/Entity/Food/FoodSaleUnits.cs` | Danh sách và logic đơn vị bán |
| `Domain/Entity/Food/FoodSizeNames.cs` | Chuẩn hóa Nhỏ/Vừa/Lớn |
| `Migrations/20260929190848_AddFlexibleFoodSaleUnits.cs` | Migration đổi database |
| `Migrations/20260929190848_AddFlexibleFoodSaleUnits.Designer.cs` | Metadata do EF Core sinh cho migration |

Nếu chỉ dùng `git add -u` hoặc chỉ commit các file đã sửa, 11 file này sẽ bị bỏ sót và Backend trên GitHub có thể không build được.

## 6. Quy ước chung khi Frontend gọi API

### 6.1. Base URL local

```text
http://localhost:5225/api
```

Ví dụ:

```text
GET http://localhost:5225/api/menu
POST http://localhost:5225/api/auth/login
```

### 6.2. Content-Type

Các request có body JSON cần gửi:

```http
Content-Type: application/json
```

### 6.3. Cách Backend đặt tên JSON

ASP.NET Core chuyển tên C# sang camelCase. Ví dụ:

- `UserId` thành `userId`.
- `FoodName` thành `foodName`.
- `SizeId` thành `sizeId`.
- `IsActive` thành `isActive`.

### 6.4. Kiểu lỗi chưa thống nhất

Một số API trả object:

```json
{
  "message": "Nội dung lỗi"
}
```

Một số API trong `ManagementController` có thể trả trực tiếp chuỗi:

```json
"Nội dung lỗi"
```

Frontend nên chuẩn hóa thông báo theo thứ tự:

1. `response.message` nếu response là object.
2. Chính response nếu response là string.
3. Thông báo mặc định nếu không có nội dung.

## 7. API tài khoản và vai trò

### 7.1. Kiểm tra hệ thống có cần tạo Admin đầu tiên không

```http
GET /api/setup/status
```

Response:

```json
{
  "requiresSetup": true
}
```

Ý nghĩa:

- `true`: chuyển tới màn thiết lập Admin đầu tiên.
- `false`: chuyển tới màn đăng nhập.

### 7.2. Tạo Admin đầu tiên

```http
POST /api/setup/first-admin
```

Request:

```json
{
  "userName": "admin",
  "email": "admin@restaurant.local",
  "password": "<MAT_KHAU_THU_NGHIEM>",
  "confirmPassword": "<MAT_KHAU_THU_NGHIEM>",
  "fullName": "Quản trị viên",
  "phone": "0900000000"
}
```

Validation:

- `userName`: bắt buộc, tối đa 100 ký tự.
- `email`: bắt buộc, đúng định dạng email, tối đa 150 ký tự.
- `password`: từ 6 đến 128 ký tự.
- `confirmPassword`: phải giống `password`.
- `fullName`: bắt buộc, tối đa 150 ký tự.
- `phone`: tối đa 20 ký tự.

Thành công: HTTP 201.

```json
{
  "message": "Tài khoản Admin đầu tiên đã được tạo.",
  "data": {
    "userId": 1,
    "userName": "admin",
    "fullName": "Quản trị viên",
    "email": "admin@restaurant.local",
    "phone": "0900000000",
    "isActive": true,
    "createdAt": "2026-10-01T00:00:00Z",
    "roles": ["Admin"]
  }
}
```

### 7.3. Đăng nhập

```http
POST /api/auth/login
```

Request:

```json
{
  "userName": "admin hoặc admin@restaurant.local",
  "password": "<MAT_KHAU_THU_NGHIEM>"
}
```

Response thành công:

```json
{
  "message": "Login successful",
  "data": {
    "userId": 1,
    "userName": "admin",
    "email": "admin@restaurant.local",
    "fullName": "Quản trị viên",
    "roles": ["Admin"]
  }
}
```

Sai tài khoản hoặc mật khẩu: HTTP 401.

```json
{
  "message": "Invalid username or password"
}
```

Quan trọng: response **không có JWT, access token, refresh token hoặc session Backend**. Danh sách `roles` hiện chỉ giúp Frontend điều chỉnh giao diện, chưa bảo vệ API.

### 7.4. Danh sách nhân viên

```http
GET /api/users
```

Response là mảng:

```json
[
  {
    "userId": 1,
    "userName": "admin",
    "fullName": "Quản trị viên",
    "email": "admin@restaurant.local",
    "phone": "0900000000",
    "isActive": true,
    "createdAt": "2026-10-01T00:00:00Z",
    "roles": ["Admin"]
  }
]
```

### 7.5. Tạo nhân viên

```http
POST /api/users
```

Request:

```json
{
  "userName": "chef01",
  "email": "chef01@restaurant.local",
  "password": "<MAT_KHAU_THU_NGHIEM>",
  "confirmPassword": "<MAT_KHAU_THU_NGHIEM>",
  "fullName": "Nhân viên bếp 01",
  "phone": "0900000001",
  "roleName": "Chef"
}
```

Vai trò hợp lệ:

| `roleName` | Ý nghĩa dự kiến |
| --- | --- |
| `Admin` | Quản trị toàn hệ thống |
| `WarehouseManager` | Quản lý kho |
| `Chef` | Nhân viên bếp |
| `Cashier` | Thu ngân |
| `Waiter` | Phục vụ |

Response thành công: HTTP 201, cấu trúc tương tự response tạo Admin.

### 7.6. Gán thêm vai trò

```http
POST /api/users/{userId}/roles
```

Request:

```json
{
  "roleName": "Chef"
}
```

Hiện chưa có API mới để:

- Sửa thông tin nhân viên.
- Khóa/mở khóa nhân viên.
- Đặt lại mật khẩu.
- Xóa vai trò.
- Đăng xuất phía Backend.

## 8. API món ăn và kích cỡ

### 8.1. Response món ăn

```json
{
  "foodId": 1,
  "categoryId": 1,
  "foodName": "Cơm chiên",
  "foodDescription": "",
  "foodImageUrl": "",
  "foodPrice": 37000,
  "saleUnit": "portion",
  "allowsFractionalQuantity": false,
  "isAvailable": true,
  "isActive": true
}
```

### 8.2. Tạo hoặc sửa món

```json
{
  "categoryId": 1,
  "foodName": "Cơm chiên",
  "foodDescription": "",
  "foodImageUrl": "",
  "foodPrice": 37000,
  "saleUnit": "portion",
  "isAvailable": true
}
```

Hiện Backend đặt:

```csharp
FoodSaleUnits.WeightSalesEnabled = false
```

Do đó Frontend phải gửi:

```json
"saleUnit": "portion"
```

Nếu gửi `kg`, Backend trả HTTP 400 với thông báo hiện chỉ bán theo phần.

### 8.3. Danh sách món, bao gồm món đã ngừng

```http
GET /api/foods?includeInactive=true
```

Nếu không truyền `includeInactive=true`, Backend chỉ trả món đang hoạt động.

### 8.4. Bật/tắt khả năng bán tạm thời

```http
PATCH /api/foods/{foodId}/availability
```

```json
{
  "isAvailable": false
}
```

`isAvailable=false` nghĩa là món vẫn tồn tại nhưng tạm hết hoặc tạm ngừng bán.

### 8.5. Ngừng sử dụng hoặc khôi phục món

```http
PATCH /api/foods/{foodId}/active
```

```json
{
  "isActive": false
}
```

Hoặc khôi phục:

```json
{
  "isActive": true
}
```

Khi khôi phục, Backend vẫn đặt `isAvailable=false`. Admin cần bật lại trạng thái đang bán bằng API availability.

`DELETE /api/foods/{foodId}` cũng là xóa mềm, tương đương đặt `isActive=false`.

### 8.6. Kích cỡ món

API:

```text
GET    /api/foods/{foodId}/sizes
POST   /api/foods/{foodId}/sizes
PUT    /api/foods/{foodId}/sizes/{sizeId}
PATCH  /api/foods/{foodId}/sizes/{sizeId}/default
DELETE /api/foods/{foodId}/sizes/{sizeId}
```

Body tạo/sửa:

```json
{
  "sizeName": "Vừa",
  "sizePrice": 37000,
  "isDefault": true
}
```

Tên được chấp nhận:

- `Nhỏ` hoặc `nho`.
- `Vừa` hoặc `vua`.
- `Lớn` hoặc `lon`.

Backend chuẩn hóa và trả về đúng dấu: `Nhỏ`, `Vừa`, `Lớn`.

## 9. API menu dành cho màn Đặt món

```http
GET /api/menu
```

Response rút gọn:

```json
[
  {
    "categoryId": 1,
    "categoryName": "Món chính",
    "categoryDescription": "",
    "foods": [
      {
        "foodId": 1,
        "foodName": "Cơm chiên",
        "foodDescription": "",
        "foodImageUrl": "",
        "foodPrice": 37000,
        "saleUnit": "portion",
        "allowsFractionalQuantity": false,
        "sizes": [
          {
            "sizeId": 10,
            "sizeName": "Nhỏ",
            "sizePrice": 30000,
            "isDefault": false
          },
          {
            "sizeId": 11,
            "sizeName": "Vừa",
            "sizePrice": 37000,
            "isDefault": true
          },
          {
            "sizeId": 12,
            "sizeName": "Lớn",
            "sizePrice": 50000,
            "isDefault": false
          }
        ],
        "toppings": []
      }
    ]
  }
]
```

Backend chỉ đưa vào menu:

- Danh mục đang hoạt động.
- Món có `isActive=true` và `isAvailable=true`.
- Kích cỡ đang hoạt động và có tên Nhỏ/Vừa/Lớn.
- Topping đang hoạt động và đang bán.

Frontend không được tự dùng một `sizeId` mặc định cho mọi lựa chọn. Người dùng chọn kích cỡ nào thì phải gửi đúng `sizeId` đó khi tạo đơn.

## 10. API đơn hàng

### 10.1. Tạo đơn và gửi bếp

```http
POST /api/orders
```

Request:

```json
{
  "tableId": 1,
  "createdBy": 1,
  "items": [
    {
      "sizeId": 11,
      "quantity": 2,
      "note": "Ít cay",
      "toppings": []
    },
    {
      "sizeId": 12,
      "quantity": 1,
      "note": "",
      "toppings": []
    }
  ]
}
```

Backend thực hiện các bước:

1. Kiểm tra bàn tồn tại và đang hoạt động.
2. Kiểm tra kích cỡ tồn tại và đang hoạt động.
3. Kiểm tra món đang hoạt động và đang bán.
4. Kiểm tra kích cỡ thuộc Nhỏ/Vừa/Lớn.
5. Kiểm tra số lượng tối đa 3 chữ số thập phân.
6. Vì bán theo kg đang tắt, số lượng hiện phải là số nguyên.
7. Kiểm tra mỗi kích cỡ có đúng một công thức đang hoạt động.
8. Kiểm tra công thức có nguyên liệu.
9. Tính tổng lượng nguyên liệu cần dùng.
10. Kiểm tra tồn kho đủ.
11. Tạo order và order item.
12. Tạo phiếu bếp và các dòng món bếp.
13. Trừ tồn kho và ghi lịch sử kho.
14. Đổi trạng thái bàn thành đang phục vụ.

Các lỗi Frontend cần hiển thị:

| HTTP | Trường hợp thường gặp |
| --- | --- |
| 400 | Không tìm thấy bàn/kích cỡ/topping |
| 409 | Kích cỡ không hợp lệ, quantity không hợp lệ, chưa có công thức, có nhiều công thức, công thức rỗng, không đủ kho |

### 10.2. Lấy chi tiết đơn

```http
GET /api/orders/{orderId}
```

Response:

```json
{
  "orderId": 1,
  "tableId": 1,
  "status": "SentToKitchen",
  "subtotal": 124000,
  "discountAmount": 0,
  "taxAmount": 0,
  "totalAmount": 124000,
  "createdBy": 1,
  "createdAt": "2026-10-01T00:00:00Z",
  "updatedAt": "2026-10-01T00:00:00Z",
  "items": [
    {
      "id": 1,
      "sizeId": 11,
      "foodName": "Cơm chiên",
      "sizeName": "Vừa",
      "saleUnit": "portion",
      "quantity": 2,
      "unitPrice": 37000,
      "lineTotal": 74000,
      "note": "Ít cay",
      "status": "Pending"
    }
  ]
}
```

## 11. API Bếp

### 11.1. Danh sách phiếu bếp

```http
GET /api/management/kitchen/orders
```

### 11.2. Danh sách món trong phiếu

```http
GET /api/management/kitchen/orders/{kitchenOrderId}/items
```

Response:

```json
[
  {
    "id": 1,
    "kitchenOrderId": 1,
    "orderItemId": 1,
    "foodName": "Cơm chiên",
    "sizeName": "Vừa",
    "saleUnit": "portion",
    "quantity": 2,
    "status": "Pending",
    "note": "Ít cay"
  }
]
```

### 11.3. Đổi trạng thái từng món

```http
PATCH /api/management/kitchen/items/{itemId}/status
```

```json
{
  "status": "Completed"
}
```

Trạng thái hợp lệ:

- `Pending`
- `Preparing`
- `Ready`
- `Completed`
- `Cancelled`

### 11.4. Đổi trạng thái toàn phiếu

```http
PATCH /api/management/kitchen/orders/{kitchenOrderId}/status
```

```json
{
  "status": "Preparing"
}
```

Trạng thái hợp lệ gồm `Pending`, `Accepted`, `Preparing`, `Ready`, `Completed`, `Cancelled`.

## 12. API công thức và nguyên liệu

### 12.1. Đơn vị nguyên liệu hợp lệ

Backend hiện chỉ nhận:

- `g`
- `kg`
- `ml`
- `l`
- `cái`

Đây là đơn vị **nguyên liệu**, không phải đơn vị bán món. Một món vẫn có thể bán theo phần trong khi công thức dùng gram hoặc kilogram nguyên liệu.

### 12.2. Danh sách công thức

```http
GET /api/management/recipes
GET /api/management/recipes?includeInactive=true
```

Response:

```json
[
  {
    "recipeId": 1,
    "foodId": 1,
    "foodName": "Cơm chiên",
    "sizeId": 11,
    "sizeName": "Vừa",
    "name": "Công thức cơm chiên vừa",
    "version": "1",
    "isActive": true,
    "ingredientCount": 3
  }
]
```

### 12.3. Chi tiết công thức

```http
GET /api/management/recipes/{recipeId}
```

```json
{
  "recipeId": 1,
  "foodId": 1,
  "foodName": "Cơm chiên",
  "sizeId": 11,
  "sizeName": "Vừa",
  "name": "Công thức cơm chiên vừa",
  "version": "1",
  "isActive": true,
  "ingredients": [
    {
      "ingredientId": 1,
      "ingredientName": "Gạo",
      "unit": "g",
      "quantity": 250
    }
  ]
}
```

### 12.4. Tạo hoặc sửa công thức

```http
POST /api/management/recipes
PUT  /api/management/recipes/{recipeId}
```

```json
{
  "sizeId": 11,
  "name": "Công thức cơm chiên vừa",
  "version": "1",
  "ingredients": [
    {
      "ingredientId": 1,
      "quantity": 250
    },
    {
      "ingredientId": 2,
      "quantity": 2
    }
  ]
}
```

Quy tắc:

- Kích cỡ phải tồn tại, đang hoạt động và thuộc Nhỏ/Vừa/Lớn.
- Tên công thức không được trống.
- Phải có ít nhất một nguyên liệu.
- Không được lặp cùng nguyên liệu trong một công thức.
- Quantity nguyên liệu phải lớn hơn 0.
- Nguyên liệu phải tồn tại và đang hoạt động.
- Mỗi kích cỡ chỉ có một công thức đang hoạt động.

### 12.5. Tắt hoặc khôi phục công thức

```http
PATCH /api/management/recipes/{recipeId}/active?active=false
PATCH /api/management/recipes/{recipeId}/active?active=true
```

Xóa mềm:

```http
DELETE /api/management/recipes/{recipeId}
```

DELETE chỉ đặt `isActive=false`, không xóa bản ghi khỏi database.

## 13. API bàn ăn

### 13.1. Xóa mềm bàn

```http
DELETE /api/restaurant-tables/{tableId}
```

Nếu bàn đang có order chưa ở một trong các trạng thái `Paid`, `Completed`, `Cancelled`, Backend trả HTTP 409:

```json
{
  "message": "Không thể ngừng sử dụng bàn đang có đơn chưa hoàn tất."
}
```

### 13.2. Ngừng sử dụng hoặc khôi phục bàn

```http
PATCH /api/restaurant-tables/{tableId}/maintenance?enabled=true
PATCH /api/restaurant-tables/{tableId}/maintenance?enabled=false
```

- `enabled=true`: ngừng sử dụng bàn.
- `enabled=false`: khôi phục bàn.
- Thành công trả HTTP 204, không có response body.
- Bàn đang có đơn không được chuyển sang maintenance.

## 14. Thay đổi database

Migration mới:

```text
20260929190848_AddFlexibleFoodSaleUnits
```

Migration thực hiện:

1. Đổi `order_items.Quanlity` từ `int` sang `decimal(18,3)`.
2. Đổi `kitchen_order_items.Quanlity` từ `int` sang `decimal(18,3)`.
3. Thêm `foods.SaleUnit nvarchar(20) NOT NULL`.
4. Dữ liệu cũ của `SaleUnit` nhận mặc định `portion`.

Migration này đã xuất hiện trong bảng `__EFMigrationsHistory` của database local, nhưng hai file migration vẫn chưa được Git theo dõi.

`Program.cs` đang tự gọi:

```csharp
context.Database.Migrate();
```

Do đó khi Backend khởi động, nó sẽ tự áp dụng migration còn thiếu vào database được cấu hình.

## 15. Trạng thái database local khi kiểm tra

Kết quả đọc database `RestaurantFoodManager`:

- Có 2 tài khoản người dùng.
- Cả 2 tài khoản đang có vai trò `Admin`.
- Migration `InitialCreate` đã áp dụng.
- Migration `UpdateDatabase` đã áp dụng.
- Migration `AddFlexibleFoodSaleUnits` đã áp dụng.

Không có dữ liệu nào bị sửa trong quá trình lập tài liệu này.

## 16. Những vấn đề Frontend cần biết trước khi tích hợp hoàn chỉnh

### 16.1. Chưa có bảo mật API thật

Backend hiện chưa có:

- `AddAuthentication()`.
- JWT hoặc cookie authentication.
- `[Authorize]` trên controller.
- Policy theo vai trò.

`app.UseAuthorization()` một mình không đủ bảo vệ API.

Hệ quả:

- Frontend có thể ẩn nút theo vai trò, nhưng người khác vẫn gọi API trực tiếp.
- Bất kỳ client nào gọi được API hiện có thể tạo nhân viên với vai trò Admin.
- API đổi trạng thái Bếp chưa kiểm tra người gọi có phải Chef hay không.
- API quản lý món, bàn, kho và công thức chưa kiểm tra người gọi có phải Admin hay WarehouseManager hay không.

Frontend vẫn nên làm điều hướng theo `roles`, nhưng phải coi đây là UX tạm thời, không phải bảo mật.

### 16.2. Quy trình Admin đầu tiên còn lỗ hổng logic

Backend đang kiểm tra `Users.Any()` thay vì kiểm tra đã tồn tại người có vai trò Admin hay chưa.

Nếu database mới có một tài khoản thường được tạo qua `/api/auth/register` trước khi chạy setup:

- `GET /api/setup/status` trả `requiresSetup=false`.
- `POST /api/setup/first-admin` từ chối tạo Admin.
- Hệ thống có thể không còn cách tạo Admin qua quy trình setup.

Database local hiện đã có Admin nên chưa gặp lỗi này.

### 16.3. Không nên đưa connection string local lên môi trường thật

```json
"Server=.\\SQLEXPRESS;Database=RestaurantFoodManager;Integrated Security=True;Trust Server Certificate=True"
```

Chuỗi này chỉ phù hợp máy Windows có SQL Express local. Khi triển khai cần dùng biến môi trường hoặc secret riêng của máy chủ.

### 16.4. CORS chỉ cho Live Server local

Backend chỉ cho origin:

```text
http://localhost:5500
```

Nếu Frontend chạy ở cổng khác, domain khác hoặc HTTPS, trình duyệt sẽ chặn request cho tới khi Backend bổ sung origin đó.

### 16.5. Đơn vị món tại Bếp có thể không đồng nhất

Menu và chi tiết Order trả đơn vị đã qua `FoodSaleUnits.GetEffective()`, nhưng Kitchen hiện trả trực tiếp giá trị trong database. Nếu database có món cũ mang `saleUnit=kg`, màn Bếp có thể hiển thị khác màn Đặt món dù bán theo kg đang tắt.

### 16.6. Xóa mềm nguyên liệu và tạo lại cùng tên

Service chỉ kiểm tra trùng tên với nguyên liệu đang hoạt động, nhưng database đặt unique index cho toàn bộ tên. Nếu nguyên liệu đã bị xóa mềm rồi tạo lại cùng tên, database vẫn có thể từ chối.

### 16.7. Chưa có test tự động

Repository hiện không có project test Backend. Build thành công không đảm bảo toàn bộ luồng API và database đã được kiểm thử.

## 17. Checklist dành cho người làm Frontend

### Đăng nhập và điều hướng

- [ ] Gọi `/api/setup/status` trước khi quyết định mở Setup hay Login.
- [ ] Lưu `data.userId`, `data.userName`, `data.fullName`, `data.email`, `data.roles` sau login.
- [ ] Điều hướng theo vai trò nhưng ghi nhớ đây chưa phải bảo mật Backend.
- [ ] Xử lý HTTP 401 khi sai tài khoản hoặc mật khẩu.

### Nhân viên

- [ ] Đọc danh sách từ `GET /api/users`.
- [ ] Tạo nhân viên bằng `POST /api/users`.
- [ ] Chỉ gửi role thuộc danh sách được Backend hỗ trợ.
- [ ] Không hiển thị nút sửa/khóa/reset mật khẩu như chức năng thật vì Backend chưa có API tương ứng.

### Món và kích cỡ

- [ ] Luôn gửi `saleUnit: "portion"` khi tạo hoặc sửa món.
- [ ] Chỉ cho chọn Nhỏ/Vừa/Lớn.
- [ ] Dùng `sizePrice`, không dùng một `foodPrice` chung khi đặt món.
- [ ] Gửi đúng `sizeId` người dùng đã chọn.
- [ ] Phân biệt `isActive` và `isAvailable`.
- [ ] Sau khi khôi phục món, cho Admin bật lại trạng thái đang bán nếu cần.

### Đặt món

- [ ] Bắt buộc chọn bàn trước.
- [ ] Mỗi món khác kích cỡ phải là một dòng đơn riêng.
- [ ] Hiện chỉ gửi quantity số nguyên.
- [ ] Hiển thị lỗi món chưa có công thức.
- [ ] Hiển thị lỗi thiếu tồn kho.
- [ ] Không tự coi HTTP 409 là lỗi hệ thống; đây thường là lỗi nghiệp vụ cần hiển thị cho nhân viên.

### Bếp

- [ ] Lấy `foodName`, `sizeName`, `quantity`, `note` trực tiếp từ API items.
- [ ] Chef mới được thấy điều khiển cập nhật trạng thái ở UI.
- [ ] Người không phải Chef chỉ được xem ở UI.
- [ ] Hiểu rằng Backend hiện chưa cưỡng chế quyền Chef.

### Công thức và kho

- [ ] Tạo công thức riêng cho từng `sizeId`.
- [ ] Không lặp nguyên liệu trong cùng công thức.
- [ ] Chỉ dùng đơn vị nguyên liệu được Backend hỗ trợ.
- [ ] Hiển thị cả công thức inactive khi cần khôi phục.
- [ ] Không cho gửi đơn món chưa có đúng một công thức active.

### Bàn

- [ ] Xử lý HTTP 409 khi xóa bàn hoặc bật maintenance.
- [ ] Khôi phục bàn qua `maintenance?enabled=false`.
- [ ] Không giả định DELETE là xóa vật lý.

## 18. Kết quả kiểm tra kỹ thuật

Backend đã được build bằng:

```powershell
dotnet build .\RestaurantFoodManagerSystem\RestaurantFoodManagerSystem.csproj --no-restore
```

Kết quả:

```text
Build succeeded.
0 Warning(s)
0 Error(s)
```

Kiểm tra `git diff --check` không phát hiện lỗi whitespace nghiêm trọng.

Backend không được chạy trong lúc đánh giá này vì khi khởi động, `Database.Migrate()` có thể thay đổi database. Chỉ có truy vấn đọc database được thực hiện.

## 19. Khuyến nghị trước khi commit hoặc push Backend

1. Không commit Backend thành một commit quá lớn nếu có thể tách theo chức năng.
2. Đảm bảo thêm đủ 11 file source đang `untracked`.
3. Không đưa connection string riêng của máy lên cấu hình dùng chung cho production.
4. Sửa luồng Admin đầu tiên để kiểm tra vai trò Admin thay vì chỉ kiểm tra số lượng user.
5. Quyết định cơ chế authentication thật trước khi coi phân quyền là hoàn chỉnh.
6. Thêm `[Authorize]` và policy theo vai trò cho các API quản trị, kho, bếp và thanh toán.
7. Chuẩn hóa response lỗi thành `{ "message": "..." }`.
8. Thêm integration test cho setup, login, tạo order, trừ kho, công thức và trạng thái bếp.
9. Xác nhận migration mới được commit cùng thay đổi entity.
10. Kiểm tra lại trên database mới hoàn toàn, không chỉ database local đã có dữ liệu.

## 20. Kết luận dành cho Frontend

Backend local hiện đã cung cấp phần lớn dữ liệu cần cho giao diện Admin, Nhân viên, Món ăn, Đặt món, Bếp, Bàn và Công thức. Các hợp đồng API chính đã đủ để tiếp tục tích hợp Frontend local.

Tuy nhiên, hệ thống chưa sẵn sàng đưa ra môi trường thật vì authentication và role authorization chưa được triển khai ở Backend. Frontend có thể hoàn thiện UX theo vai trò, nhưng không nên mô tả hệ thống là đã bảo mật hoặc phân quyền hoàn chỉnh cho tới khi Backend xử lý các điểm trong mục 16.
