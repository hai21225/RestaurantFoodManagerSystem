
 <div align="center">
<pre>
██████╗  ██████╗ ███╗   ██╗ ██████╗ ██╗  ██╗ █████╗ ██╗
██╔══██╗██╔═══██╗████╗  ██║██╔════╝ ██║  ██║██╔══██╗██║
██║  ██║██║   ██║██╔██╗ ██║██║  ███╗███████║███████║██║
██║  ██║██║   ██║██║╚██╗██║██║   ██║██╔══██║██╔══██║██║
██████╔╝╚██████╔╝██║ ╚████║╚██████╔╝██║  ██║██║  ██║██║
╚═════╝  ╚═════╝ ╚═╝  ╚═══╝ ╚═════╝ ╚═╝  ╚═╝╚═╝  ╚═╝╚═╝
</pre>

<h3>NHÀ HÀNG DONGHAI</h3>
<p>ASP.NET Core + SQL Server + Docker</p>
</div>

---

Chức năng chính: quản lý bàn và đặt bàn trước, gọi món tại bàn/QR, xử lý và in phiếu
bếp, thu tiền và ca thu ngân, kho–nhập hàng, thực đơn–công thức, nhân viên–phân quyền,
báo cáo và xuất CSV. Khách hàng có thể xem thực đơn và đăng ký đặt bàn.
Bản này bổ sung gợi ý món bằng AI, trợ lý phân tích báo cáo cho quản trị viên
và phân trang cho các danh sách lớn.

## Chuẩn bị

Các lệnh dưới đây dùng **Windows PowerShell**. Cần cài:

- .NET SDK 8 và SQL Server/SQL Express đang chạy.
- Python 3 để phục vụ frontend tĩnh; không cần `npm install` hay `npm run dev`.
- Git nếu tải bằng lệnh clone. Node.js 20+ chỉ cần khi chạy test frontend.

Kiểm tra công cụ:

```powershell
dotnet --list-sdks
python --version
Get-Service -Name 'MSSQL$SQLEXPRESS'
```

Nếu SQL Express đang dừng, mở PowerShell bằng quyền Administrator và chạy
`Start-Service -Name 'MSSQL$SQLEXPRESS'`. Đổi tên dịch vụ nếu dùng SQL instance khác.

Tải source:

```powershell
git clone https://github.com/hai21225/RestaurantFoodManagerSystem.git
Set-Location .\RestaurantFoodManagerSystem
```

## Chạy nhanh cả backend và frontend bằng file BAT

## Chạy dự án

Bấm đúp **[start-backend.bat](start-backend.bat)** ở thư mục gốc, hoặc chạy:

```powershell
.\start-backend.bat
```

### 1. Nạp khóa JWT riêng trên máy và khởi động

```powershell
$taskConfigDirectory = Join-Path $env:LOCALAPPDATA 'RestaurantFoodManagerSystem'
$taskJwtKeyPath = Join-Path $taskConfigDirectory 'jwt-signing-key.txt'
New-Item -ItemType Directory -Path $taskConfigDirectory -Force | Out-Null
if (-not (Test-Path -LiteralPath $taskJwtKeyPath)) {
    $taskJwtBytes = New-Object byte[] 48
    $taskRandom = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $taskRandom.GetBytes($taskJwtBytes)
    } finally {
        $taskRandom.Dispose()
    }
    [System.IO.File]::WriteAllText($taskJwtKeyPath, [Convert]::ToBase64String($taskJwtBytes))
}
$env:Authentication__Jwt__Key = [System.IO.File]::ReadAllText($taskJwtKeyPath).Trim()
dotnet restore RestaurantFoodManagerSystem.sln
dotnet run --project RestaurantFoodManagerSystem --no-launch-profile --urls http://localhost:5225
```
## Terminal 2 — chạy frontend

Tại thư mục gốc repository:

```powershell
python -m http.server 5500 --bind localhost --directory frontend
```

Nếu máy dùng Python Launcher, thay `python` bằng `py -3`.
Mở [trang đăng nhập](http://localhost:5500/pages/login.html).
Nếu đang dùng cổng **5501**, chạy lệnh sau thay cho lệnh 5500 và mở đúng URL tương ứng:

## URL khi triển khai Docker và chia sẻ QR bàn

Trình duyệt gọi `/api/` và `/hubs/` qua tên miền frontend. Nginx chuyển tiếp cả hai
đến `BACKEND_BASE_URL`, mặc định là `http://backend:8080` trong Docker Compose.
Nếu backend chạy ở địa chỉ khác, đặt `BACKEND_BASE_URL` trong môi trường của container
frontend. Dùng địa chỉ gốc gồm giao thức và tên miền, ví dụ `https://backend.example.com`,
không kèm `/api` hoặc dấu `/` cuối.

Khi frontend đã có địa chỉ HTTPS công khai, đăng nhập trang quản trị bằng chính địa chỉ
đó và mở **Xem QR bàn**. Hộp thoại mặc định dùng địa chỉ web đang mở. Nếu trình duyệt đã
lưu địa chỉ khác, nhập tên miền công khai vào **Địa chỉ web khách truy cập** và chọn
**Cập nhật QR**. Sau đó tải lại ảnh PNG để chia sẻ vì ảnh đã tải giữ nguyên URL đã mã hóa.

## Tài khoản demo theo vai trò

Các tài khoản dưới đây do nhóm bàn giao, đã kiểm tra đăng nhập và đúng vai trò trên
database gốc `RestaurantFoodManager`

| Vai trò | Tên đăng nhập hoặc email | Mật khẩu |
| --- | --- | --- |
| Bếp (`Chef`) | `chef@restaurant.local` | `123456` |
| Phục vụ (`Waiter`) | `waiter@restaurant.local` | `123456` |
| Thu ngân (`Cashier`) | `cashier@restaurant.local` | `123456` |
| Quản trị (`Admin`) | `admin@restaurant.local` | `123456` |
| Nhân viên kho (`WarehouseManager`) | `warehouse@restaurant.local` | `123456` |





