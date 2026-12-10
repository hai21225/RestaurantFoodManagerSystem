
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

### Bật HTTPS trên Azure VM

Để GitHub Actions tự build/push, SSH deploy và thiết lập HTTPS, xem [hướng dẫn CI/CD](deploy/README.md).
Các bước bên dưới dành cho triển khai thủ công.

Tên miền triển khai: `donghai.centralindia.cloudapp.azure.com`.
Nginx frontend xử lý HTTPS; backend tiếp tục nghe HTTP nội bộ tại `backend:8080`.
Chứng chỉ được tạo và lưu trong Docker volume `letsencrypt` trên VM.

**Chuẩn bị:**

- DNS của tên miền phải trỏ đến Public IP của VM.
- Azure NSG cho phép inbound TCP 80 và 443. Firewall của VM, nếu bật, cũng phải cho phép hai cổng này.
- Chờ GitHub Actions build/push image frontend mới có đường dẫn xác thực ACME.
- Chép `docker-compose.yml`, `docker-compose.https.yml` và `deploy/nginx.https.conf.template`
  sang `~/restaurant` trên VM, giữ đúng thư mục `deploy/` và giữ cấu hình `.env` riêng của VM.
  File Compose vẫn cần các biến môi trường runtime, gồm khóa JWT đã cấu hình trước đó.

**1. Cập nhật frontend ở chế độ HTTP để xin chứng chỉ lần đầu:**

Chạy từ `~/restaurant` trên VM:

```bash
sudo docker compose pull frontend
sudo docker compose up -d --no-deps frontend
curl -I http://donghai.centralindia.cloudapp.azure.com/
```

Chỉ tiếp tục khi HTTP trả về `200 OK`. Chưa dùng file Compose HTTPS ở bước này vì chứng chỉ chưa tồn tại.
Kiểm tra thêm đường xác thực chứng chỉ; lệnh `curl` dưới đây phải in ra `ready`:

```bash
sudo docker compose run --rm --no-deps --entrypoint sh certbot -c \
  'mkdir -p /var/www/certbot/.well-known/acme-challenge && printf ready > /var/www/certbot/.well-known/acme-challenge/probe'
curl --fail http://donghai.centralindia.cloudapp.azure.com/.well-known/acme-challenge/probe
```

**2. Xin chứng chỉ Let's Encrypt:**

Nhập email của bạn khi được hỏi. Lệnh dùng webroot chung với Nginx, không cần dừng frontend.

```bash
read -r -p "Email đăng ký Let's Encrypt: " CERTBOT_EMAIL
sudo docker compose run --rm --no-deps certbot certonly \
  --webroot --webroot-path /var/www/certbot \
  --cert-name donghai.centralindia.cloudapp.azure.com \
  --domain donghai.centralindia.cloudapp.azure.com \
  --email "$CERTBOT_EMAIL" --agree-tos --non-interactive
```

Chỉ chuyển sang bước 3 khi Certbot báo đã cấp chứng chỉ thành công.

**3. Kiểm tra cấu hình và bật HTTPS:**

```bash
sudo docker compose -f docker-compose.yml -f docker-compose.https.yml \
  run --rm --no-deps frontend nginx -t
sudo docker compose -f docker-compose.yml -f docker-compose.https.yml \
  up -d --no-deps frontend
curl -I https://donghai.centralindia.cloudapp.azure.com/
curl -I http://donghai.centralindia.cloudapp.azure.com/
```

HTTPS phải trả về `200 OK`; HTTP chuyển sang HTTPS bằng mã `308`.
Mở `https://donghai.centralindia.cloudapp.azure.com/` để sử dụng.
Frontend gọi API cùng origin và tự dùng `wss://` cho WebSocket.
Nếu trình duyệt từng lưu URL API khác, xóa mục `restaurant.apiBaseUrl` trong Local Storage của origin này rồi tải lại.

**Sau khi bật HTTPS, luôn dùng cả hai file Compose khi cập nhật frontend:**

```bash
sudo docker compose -f docker-compose.yml -f docker-compose.https.yml pull frontend
sudo docker compose -f docker-compose.yml -f docker-compose.https.yml up -d --no-deps frontend
```

**4. Kiểm tra và tự động gia hạn:**

```bash
sudo docker compose run --rm --no-deps certbot renew --dry-run
```

Sau khi kiểm tra thành công, mở `sudo crontab -e` và thêm dòng dưới đây để kiểm tra gia hạn hằng ngày.
Thay `/home/hai-thanh/restaurant` nếu bạn đặt bộ Compose ở đường dẫn khác.
Giữ cổng 80 mở cho các lần xác thực gia hạn.
Các biến bắt buộc của Compose phải có trong `.env` ở thư mục này; cron không kế thừa các biến `export` từ terminal.

```cron
0 3 * * * cd /home/hai-thanh/restaurant && docker compose run --rm --no-deps certbot renew --quiet && docker compose -f docker-compose.yml -f docker-compose.https.yml exec -T frontend nginx -s reload
```

Các lệnh cập nhật trên chỉ thay frontend, không chạy lại backend hoặc migration.
Giữ volume `letsencrypt` khi cập nhật container vì volume chứa chứng chỉ, khóa riêng và cấu hình gia hạn.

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





