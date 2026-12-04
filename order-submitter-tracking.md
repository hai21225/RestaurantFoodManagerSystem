# Ghi nhận người gửi món cho phiếu in, báo cáo và AI

## Mục tiêu

Lưu người thực sự gửi món và nhóm vai trò của họ tại thời điểm gửi. Khách tự gọi qua QR và nhân viên nhập qua POS đều phải được ghi nhận, kể cả khi cả hai gửi món vào cùng một đơn. Phiếu bếp và phiếu đơn dùng cùng dữ liệu để đối chiếu theo mã đơn, mã phiếu bếp và mã dòng món. Báo cáo và AI có thể tổng hợp theo dữ liệu đã lưu kể cả sau khi tài khoản đổi vai trò.

Đầu ra của đợt triển khai là dữ liệu bền vững và hai bản in đồng bộ. Phần kết nối màn Báo cáo và AI quản trị được mô tả ở cuối để triển khai sau.

## Hiện trạng đã kiểm tra

- Khách gửi `POST /api/orders` hoặc `POST /api/orders/{id}/items`. Thông tin tài khoản đi trong JWT. `TokenService` ghi `sub` và `role`, `HttpContextCurrentUser` đọc lại các claim này. [qr-order.js](../../frontend/js/pages/qr-order.js#L445) · [api.js](../../frontend/js/common/api.js#L68) · [TokenService.cs](../../RestaurantFoodManagerSystem/Application/Services/Auth/TokenService.cs#L48) · [HttpContextCurrentUser.cs](../../RestaurantFoodManagerSystem/Infrastructure/Auth/HttpContextCurrentUser.cs#L18)
- `Orders.CreatedBy` là người mở đơn. `Orders.CustomerUserId` có thể đến từ khách tự đặt hoặc từ đặt bàn khi nhân viên mở đơn hộ. `OrderItemStatusHistory.ChangedBy` đã ghi người thao tác khi tạo dòng món. `KitchenOrder` hiện có mã đơn và thời điểm gửi, chưa có ID người gửi hay nhóm vai trò của đợt. [OrderService.cs — tạo đơn](../../RestaurantFoodManagerSystem/Application/Services/Order/OrderService.cs#L209) · [OrderService.cs — audit tạo món](../../RestaurantFoodManagerSystem/Application/Services/Order/OrderService.cs#L1124) · [KitchenOrder.cs](../../RestaurantFoodManagerSystem/Domain/Entity/Kitchen/KitchenOrder.cs)
- Truy vấn của bếp lấy tên từ `Orders.CreatedBy` rồi trả thành `waiterName`. Thẻ bếp và mẫu in đều gắn nhãn cố định **Phục vụ**. Nhân viên gửi thêm vào đơn do khách mở cũng có thể bị gán tên khách trên phiếu mới. [KitchenService.Queries.cs](../../RestaurantFoodManagerSystem/Application/Services/Kitchen/KitchenService.Queries.cs#L31) · [kitchen.js](../../frontend/js/pages/kitchen.js#L90) · [kitchen-printing.js](../../frontend/js/common/kitchen-printing.js#L74)
- Trong kế hoạch này, **phiếu đơn** là nút **In phiếu đơn** ở màn Thanh toán, dùng chi tiết một đơn cho cả bản tạm tính và bản đã thanh toán. Nút **Tạm tính theo bàn** dùng nguồn dữ liệu tổng hợp riêng. [payment.html](../../frontend/pages/payment.html#L115) · [payment.js](../../frontend/js/pages/payment.js#L241) · [payment.js — luồng bấm in](../../frontend/js/pages/payment.js#L317)

## Dữ liệu đề xuất lưu

Mỗi bản ghi `KitchenOrder` đã đại diện cho một phiếu bếp. Luồng mở đơn và gọi thêm đều tạo một phiếu mới cho mỗi lượt gửi thành công. Tận dụng bản ghi này để lưu thuộc tính của lượt gửi.

| Trường đề xuất | Ý nghĩa |
| --- | --- |
| `SubmittedByUserId` | ID tài khoản thực hiện, lấy từ danh tính đã xác thực ở backend. Dùng để tra tên hiển thị và truy vết. |
| `SubmittedByType` | `Customer` hoặc `Staff`, chốt từ vai trò được dùng để xử lý yêu cầu tại thời điểm gửi. Đọc giá trị đã lưu khi in và tổng hợp. |
| `SubmissionKind` | `OrderSubmission` cho lượt mở đơn hoặc gọi thêm. `QuantityIncrease` cho phiếu mới phát sinh khi POS tăng số lượng. Trường này giúp báo cáo đếm đúng lượt đặt món. |
| `KitchenOrderId`, `OrderId`, `SentAt` | Tái sử dụng mã phiếu, mã đơn và thời điểm gửi hiện có. Lọc và lưu thời gian theo UTC, hiển thị giờ Việt Nam trên phiếu. |
| `KitchenOrderItem.OrderItemId` | Tái sử dụng liên kết đến từng dòng món để đối chiếu hai bản in. |

- `Customer` áp dụng cho luồng khách theo `IsCustomerOnlyCaller()`. `Waiter` hoặc `Admin` đi qua luồng POS và được ghi là `Staff`, kể cả tài khoản đồng thời có vai trò `Customer`. Dùng chính quy tắc đang bảo vệ hai endpoint gửi món. [OrderService.Queries.cs](../../RestaurantFoodManagerSystem/Application/Services/Order/OrderService.Queries.cs#L339) · [AuthorizationServiceCollectionExtensions.cs](../../RestaurantFoodManagerSystem/Infrastructure/Auth/AuthorizationServiceCollectionExtensions.cs#L60)
- Ghi thông tin cùng transaction với phiếu và các dòng món. Với yêu cầu HTTP đã xác thực, actor dùng để ghi dữ liệu phải khớp ID người gửi trong JWT. DTO cũ vẫn có thể mang `createdBy` hoặc `changedBy` để tương thích. Kiểm tra nhánh fallback về người mở đơn trong `ResolveExistingActorAsync` để tránh gán sai nguồn khi actor từ JWT không còn hợp lệ. [CurrentUserExtensions.cs](../../RestaurantFoodManagerSystem/Application/Common/CurrentUserExtensions.cs#L14) · [CurrentUserExtensions.cs — fallback](../../RestaurantFoodManagerSystem/Application/Common/CurrentUserExtensions.cs#L51)
- Dữ liệu lịch sử cần giữ được nhóm vai trò khi quyền tài khoản đổi. Tên hiển thị trong phạm vi này lấy từ hồ sơ theo ID đã lưu, nên tên có thể đổi khi tài khoản cập nhật. Nếu cần bản in lại giữ đúng tên từng được in, đó là yêu cầu lưu thêm tên tại thời điểm gửi.
- Các cột mới cho phép `NULL` để hỗ trợ phiếu cũ. Khi thiếu căn cứ lịch sử, hiển thị **Người gửi: Chưa xác định** và đưa phiếu vào nhóm **Chưa xác định** trong thống kê. Log tạo dòng món có thể giúp tìm ID người thao tác, nhưng thường thiếu vai trò tại thời điểm đó. Chỉ điền dữ liệu lịch sử khi có bằng chứng đủ cho từng trường. Tránh lấy vai trò hiện tại hoặc `CustomerUserId` để phân loại lại cả đơn.

## Các file cần tác động

### Backend và dữ liệu

| File | Vị trí và thay đổi |
| --- | --- |
| [KitchenOrder.cs](../../RestaurantFoodManagerSystem/Domain/Entity/Kitchen/KitchenOrder.cs) | Thêm thông tin người gửi và loại lượt gửi. |
| [AppDbContext.ModelConfiguration.cs](../../RestaurantFoodManagerSystem/Infrastructure/Persistence/AppDbContext.ModelConfiguration.cs#L261) | Cập nhật mapping `kitchen_orders`, nullability, giá trị hợp lệ và quan hệ với người dùng theo quy ước EF Core hiện có. Tạo migration mới sau khi được duyệt. |
| [OrderService.cs](../../RestaurantFoodManagerSystem/Application/Services/Order/OrderService.cs#L109) | Trong `CreateCoreAsync`, ghi nguồn lên phiếu đầu tiên sau khi xác định actor. Trong [`AddItemsAsync`](../../RestaurantFoodManagerSystem/Application/Services/Order/OrderService.cs#L293), dùng actor của yêu cầu gọi thêm để ghi phiếu mới. Giữ transaction và quy tắc `Idempotency-Key` hiện có. |
| [OrderService.cs — `AdjustItemQuantityAsync`](../../RestaurantFoodManagerSystem/Application/Services/Order/OrderService.cs#L626) | Nếu tăng số lượng tạo phiếu bếp mới, ghi actor của thao tác với loại `QuantityIncrease`. Nếu thao tác dùng lại phiếu cũ hoặc tăng số lượng trên dòng chờ, giữ nguồn của phiếu cũ và dùng audit dòng món để lưu người chỉnh. |
| [KitchenService.Queries.cs](../../RestaurantFoodManagerSystem/Application/Services/Kitchen/KitchenService.Queries.cs#L21) và [KitchenOrderResponse.cs](../../RestaurantFoodManagerSystem/Application/DTO/Responses/Management/KitchenOrderResponse.cs#L6) | Trả người gửi từ phiếu cho danh sách, hàng chờ và chi tiết. Bổ sung thuộc tính `submittedByType`, `submittedByName` và `submissionKind` theo hợp đồng được duyệt. Giữ `waiterName` cho client cũ. Sửa [`GetQueueAsync`](../../RestaurantFoodManagerSystem/Application/Services/Kitchen/KitchenService.Queries.cs#L71) để tìm theo tên người gửi đang hiển thị trước khi phân trang. Giữ tìm theo bàn và món. |
| [OrderService.Queries.cs — `GetAsync`](../../RestaurantFoodManagerSystem/Application/Services/Order/OrderService.Queries.cs#L9) và [OrderDetailResponse.cs](../../RestaurantFoodManagerSystem/Application/DTO/Responses/Order/OrderDetailResponse.cs#L8) | Bổ sung danh sách đợt gửi, ví dụ `kitchenSubmissions`, với mã phiếu, `sentAt`, loại lượt, nhóm và tên người gửi, cùng các `orderItemIds`. Truy vấn theo mã đơn và nạp dữ liệu theo lô. Chỉ trả phần truy vết này cho luồng nội bộ có quyền, giữ kiểm tra quyền sở hữu khi khách đọc đơn của mình. |

Các điểm cần đọc khi sửa:

- [OrdersController.cs](../../RestaurantFoodManagerSystem/Api/Controllers/Order/OrdersController.cs#L13) và [ManagementController.cs](../../RestaurantFoodManagerSystem/Api/Controllers/Management/ManagementController.cs#L341) giữ route và policy hiện có. Soát cả luồng hàng chờ phân trang và tải phiếu đóng để in lại.
- [KitchenService.cs — `SplitKitchenOrderItemLineAsync`](../../RestaurantFoodManagerSystem/Application/Services/Kitchen/KitchenService.cs#L981) tạo dòng tách trong cùng phiếu và ghi người thao tác bếp vào audit. Xác nhận tách dòng, nhận món, hoàn thành và hủy món đều giữ thông tin người gửi đã lưu trên phiếu.
- [UsersController.cs](../../RestaurantFoodManagerSystem/Api/Controllers/Users/UsersController.cs#L26) và [RolesController.cs](../../RestaurantFoodManagerSystem/Api/Controllers/Users/RolesController.cs#L11) giải thích vì sao frontend dùng thẳng dữ liệu người gửi trong DTO. `/api/users/me` trả về người đăng nhập để in, còn `/api/users/{id}` và `/api/roles` yêu cầu Admin.
- [qr-order.js](../../frontend/js/pages/qr-order.js#L445), [api.js](../../frontend/js/common/api.js#L68) và [order-session.js](../../frontend/js/common/order-session.js#L112) là đường gửi QR và POS để đối chiếu. Backend có sẵn danh tính từ JWT nên giữ payload gửi món như hiện tại.

### Frontend và bản in

| File | Vị trí và thay đổi |
| --- | --- |
| [kitchen.js](../../frontend/js/pages/kitchen.js#L90) | Thẻ bếp hiện **Khách hàng: tên**, **Nhân viên: tên** hoặc **Người gửi: Chưa xác định**. Đồng bộ bộ lọc tại client nếu màn dùng chế độ tìm kiếm cũ. |
| [kitchen-printing.js](../../frontend/js/common/kitchen-printing.js#L37) | `renderSlip` dùng tên và nhóm đã được backend xác định. Duy trì cách escape dữ liệu và các mã `Phiếu`, `Đơn`, `Dòng món`. Bản xem trước và bản in thật cùng gọi hàm này. |
| [kitchen-session.js](../../frontend/js/common/kitchen-session.js#L60) và [kitchen-print-controller.js](../../frontend/js/common/kitchen-print-controller.js#L64) | Kiểm tra payload mới đi qua đủ các nhánh tải phiếu mở và phiếu đóng. Khi dữ liệu người gửi thay đổi giữa lúc xem trước và xác nhận in, luồng kiểm tra trước khi in phải dùng dữ liệu vừa tải và cho người dùng xem lại theo cơ chế hiện tại. |
| [payment.js — `receipt`](../../frontend/js/pages/payment.js#L241) và [payment-session.js — `loadOrder`](../../frontend/js/common/payment-session.js#L83) | Bản in từng đơn liệt kê người gửi theo đợt với nhãn giống phiếu bếp. Nối theo `KitchenOrderId` và `OrderItemId` để đơn có nhiều người gửi vẫn đối chiếu được. Ví dụ `Phiếu #23 · Dòng món #29 · Khách hàng: Ngọc Đông Trần` nếu dữ liệu xác nhận. Giữ cách tính và trình bày tiền hiện có. |
| [kitchen.html](../../frontend/pages/kitchen.html#L135) và [payment.html](../../frontend/pages/payment.html#L187) | Cập nhật tham số version của script thực sự sửa để trình duyệt tải đúng bản mới. Giữ mẫu in và giao diện Sahara hiện có. |

## Dữ liệu cho báo cáo và AI

- Chỉ số đầu tiên nên là **số lượt gửi món theo nhóm người gửi**, đếm theo `KitchenOrderId` của `OrderSubmission` trong khoảng `SentAt`. Một lượt có nhiều dòng món vẫn được tính một lần. Có thể thống kê riêng số phiếu do tăng số lượng. Hiển thị số phiếu cũ chưa phân loại khi kỳ báo cáo chứa dữ liệu lịch sử.
- Nếu cần chỉ số **số đơn từng có khách tự gọi**, đếm `OrderId` duy nhất trong nhóm phù hợp. Một đơn có thể xuất hiện trong cả nhóm khách và nhân viên. Khi hiển thị tổng số đơn, tính tổng `OrderId` duy nhất của cả kỳ.
- Số lượng từng dòng có thể bị chỉnh hoặc tách sau khi gửi. Chỉ số **số phần ban đầu theo nguồn** cần dữ liệu số lượng tại thời điểm gửi hoặc một quy tắc tính được duyệt riêng. Các chỉ số lượt gửi cũng có ý nghĩa riêng với số đơn đã thanh toán và doanh thu.
- Khi làm báo cáo, đặt truy vấn tổng hợp ở [ReportService.cs](../../RestaurantFoodManagerSystem/Application/Services/Report/ReportService.cs#L79). Nếu cần cung cấp qua API, dùng policy `AdminOnly` của [ReportsController.cs](../../RestaurantFoodManagerSystem/Api/Controllers/Report/ReportsController.cs#L8). [AiAdminAnalyticsService.cs — `BuildKitchenSliceAsync`](../../RestaurantFoodManagerSystem/Application/Services/Ai/AiAdminAnalyticsService.cs#L617) là nơi tích hợp số liệu bếp vào ngữ cảnh AI. Cho AI đọc cùng số liệu tổng hợp, kèm khoảng thời gian và số bản ghi chưa xác định. Truy vấn tổng hợp này chỉ cần nhóm vai trò và số đếm.

## Thứ tự triển khai và nghiệm thu

1. Chốt tên trường, mapping và các thuộc tính bổ sung trong response. Theo `AGENTS.md`, cần người dùng duyệt trước khi thay schema, tạo migration hoặc đổi hợp đồng API công khai. Kiểm tra migration trên cơ sở dữ liệu thử, kể cả khi đã có các phiếu cũ.
2. Ghi dữ liệu qua các đường tạo phiếu. Kiểm tra actor đọc lại từ database, yêu cầu thất bại không để lại lượt gửi, và gửi lại cùng `Idempotency-Key` chỉ sinh một phiếu. Mở rộng các ca sẵn có trong [ActorFromTokenTests.cs](../../RestaurantFoodManagerSystem.Tests/ActorFromTokenTests.cs), [V2ReservationShiftQrTests.cs](../../RestaurantFoodManagerSystem.Tests/V2ReservationShiftQrTests.cs), [CoreOrderKitchenTests.cs](../../RestaurantFoodManagerSystem.Tests/CoreOrderKitchenTests.cs), [OrdersFlowTests.cs](../../RestaurantFoodManagerSystem.Tests/OrdersFlowTests.cs) và [Phase2MoneyTests.cs](../../RestaurantFoodManagerSystem.Tests/Phase2MoneyTests.cs).
3. Hoàn thiện truy vấn và hiển thị. Mở rộng [FrontendPaginationTests.cs](../../RestaurantFoodManagerSystem.Tests/FrontendPaginationTests.cs) cho tìm theo người gửi và tải phiếu đã đóng. Kiểm tra [kitchen-view.test.cjs](../../frontend/tests/kitchen-view.test.cjs), [kitchen-printing.test.cjs](../../frontend/tests/kitchen-printing.test.cjs), [kitchen-print-controller.test.cjs](../../frontend/tests/kitchen-print-controller.test.cjs) và [payment-page.test.cjs](../../frontend/tests/payment-page.test.cjs) cho hai bản in và bản xem trước.
4. Chạy `dotnet build RestaurantFoodManagerSystem.sln`, `dotnet test RestaurantFoodManagerSystem.Tests` và test frontend liên quan. Kiểm tra thủ công hai bản xem trước trong môi trường thử bằng đúng tài khoản Customer, Waiter, Chef và Cashier.

| Ca nghiệm thu | Kết quả cần thấy |
| --- | --- |
| Khách tự mở đơn hoặc gọi thêm qua QR | Phiếu mới lưu ID khách và `Customer`. Bếp và phiếu đơn hiện **Khách hàng: tên** cho đợt đó. |
| Nhân viên mở đơn hộ khách có đặt bàn | Dù đơn có `CustomerUserId`, phiếu mới lưu ID nhân viên và `Staff`. |
| Khách và nhân viên gửi trong cùng một đơn | Mỗi đợt giữ đúng người gửi. Hai bản in khớp theo mã phiếu và dòng món. |
| Một lượt nhiều món, gửi lại cùng key | Có nhiều tờ món khi in bếp, nhưng chỉ một phiếu bếp trong dữ liệu và một lượt trong thống kê. |
| Nhân viên tăng số lượng, bếp tách hoặc nhận món | Phiếu mới do tăng số lượng có loại riêng. Mọi thao tác trên phiếu đã có giữ nguyên người gửi của phiếu, audit vẫn ghi người thao tác. |
| Tài khoản đổi vai trò sau khi đã gửi | In lại và thống kê vẫn dùng nhóm vai trò đã lưu ở lượt gửi. |
| Phiếu lịch sử thiếu thông tin | Vẫn tải và in được, hiển thị **Người gửi: Chưa xác định**. |
| Tìm theo người gửi và in lại phiếu đóng | Tìm theo tên khớp với thẻ bếp trước phân trang. Bản in lại dùng đúng nguồn của phiếu được chọn. |
| Khách gọi API đọc chi tiết đơn của mình | Giữ quyền xem đơn hiện hữu. Dữ liệu truy vết nội bộ thuộc response dành cho vai trò được cấp quyền. |

Phiếu thực tế `#23`, đơn `#16`, dòng món `#29` chưa được truy vấn. Khi cần đối chiếu, dùng tài khoản được cấp quyền lấy `GET /api/management/kitchen/orders/23/items` và `GET /api/orders/16/item-history`, rồi kiểm tra `ChangedBy` trên sự kiện tạo dòng `#29`. Bước này xác nhận được ID đã ghi trong audit nếu bản ghi còn tồn tại. Kế hoạch được lập từ source và test hiện có.

## Kết quả triển khai ngày 04/12/2026

- Đã thêm ba cột nullable trên `kitchen_orders` và migration `20261204062633_AddKitchenSubmissionTracking`, kèm khóa ngoại người gửi và ràng buộc các giá trị hợp lệ. Không tự suy đoán hay điền nguồn cho phiếu cũ.
- Tạo đơn, gọi thêm và tăng số lượng tạo phiếu mới đều lưu actor từ danh tính đã xác thực. Phiếu được dùng lại giữ nguồn ban đầu; audit tiếp tục ghi người chỉnh. Tài khoản không tồn tại hoặc bị vô hiệu hóa không được fallback sang người mở đơn.
- API bếp trả `submittedByUserId`, `submittedByType`, `submittedByName`, `submissionKind`, giữ `waiterName` tương thích. Chi tiết đơn nội bộ trả `kitchenSubmissions` với `kitchenOrderId`, `sentAt`, bốn trường nguồn và `orderItemIds`. Response cho khách không chứa `kitchenSubmissions`, kể cả khi đọc lại kết quả idempotency được tạo lúc tài khoản còn quyền nhân viên.
- Thẻ bếp, phiếu bếp và phiếu từng đơn dùng chung quy tắc nhãn. Bản xem trước và bản in cùng nội dung; kiểm tra trước khi in yêu cầu xem lại nếu nguồn thay đổi. Tạm tính theo bàn tiếp tục dùng dữ liệu tổng hợp riêng.
- Đã bổ sung test cho nguồn theo từng lượt, JWT, vai trò kép/đổi vai trò, ownership, retry, tăng số lượng, bếp tách/hủy dòng, tìm kiếm trước phân trang, phiếu cũ và hai bản in. Test HTTP dùng JWT thật trong môi trường thử với Customer, Waiter, Chef và Cashier.
- Đã chạy migration trên SQLite thử có phiếu cũ và kiểm tra model không còn thay đổi thiếu migration. Đã kiểm tra trực quan hai modal xem trước bằng dữ liệu giả lập chỉ đọc, gồm nguồn khách/nhân viên/chưa xác định và phiếu bếp khổ 80/58 mm. Chưa nghiệm thu thủ công toàn luồng bằng bốn tài khoản trên SQL Server vận hành hoặc máy in vật lý.
- Kiểm tra cuối: build solution ở cấu hình Release thành công, 0 warning/error; backend 829 ca đạt, 7 ca skip sẵn có; frontend 406 ca đạt. Script nâng schema cho SQL Server đã được tạo và kiểm tra, chưa chạy trên database vận hành. Dùng Release vì backend Debug đang chạy giữ khóa file đầu ra.

### Khi đưa bản mới vào chạy

Migration chưa được áp dụng lên database vận hành. Với đúng connection string và cấu hình môi trường, chạy từ thư mục repository:

```powershell
dotnet ef database update --project RestaurantFoodManagerSystem --context AppDbContext --configuration Release
```

Sau đó khởi động lại backend với bản build mới và tải lại frontend. Phiếu tạo trước migration vẫn hiển thị **Người gửi: Chưa xác định**; phiếu tạo từ bản mới sẽ có nguồn theo từng lượt. Phần tổng hợp và giao diện Báo cáo/AI vẫn dành cho đợt tiếp theo như phạm vi ban đầu.
