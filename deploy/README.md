# CI/CD GitHub Actions → Docker Hub → Azure VM

Workflow: [`.github/workflows/docker-publish.yml`](../.github/workflows/docker-publish.yml).
Tự chạy khi push lên `main`, hoặc chọn `main` khi chạy tay trong tab Actions.
Các lần chạy được xếp hàng để không triển khai đồng thời lên cùng VM.

## Luồng chạy

1. Chạy test backend/frontend, test script triển khai và kiểm tra Compose.
2. Build/push `haint21/restaurant-backend` và `haint21/restaurant-frontend` với tag `latest` và SHA commit.
   Namespace được lấy từ `DOCKERHUB_USERNAME`.
3. Sau khi cả hai image thành công, SSH vào VM và chép các file Compose, template Nginx và script triển khai.
4. Pull đúng hai image theo SHA của lần chạy. Giữ container SQL Server đang có cùng các named volume.
5. Nếu chưa có chứng chỉ, khởi động frontend HTTP và xin chứng chỉ Let's Encrypt bằng webroot.
   Nếu đã có chứng chỉ, giữ chế độ HTTPS khi thay frontend.
6. Kiểm tra Nginx, bật HTTPS, kiểm tra API và cài lịch gia hạn chứng chỉ hai lần mỗi ngày.
7. GitHub runner kiểm tra HTTPS và `/api/foods` từ ngoài VM; TLS phải hợp lệ.

Workflow làm rỗng các trường mật khẩu/key trong `appsettings.json` trên runner trước khi build image backend.
Cấu hình runtime vẫn được lấy từ Compose và `.env` riêng của VM.
Các bài test migration SQL Server có điều kiện `C23_TEST_SQLSERVER` sẽ tự skip khi biến này chưa được cấu hình;
CI mặc định không kết nối database của VM.

## GitHub Repository secrets

Vào repository → **Settings → Secrets and variables → Actions → New repository secret**:

| Tên | Giá trị |
| --- | --- |
| `DOCKERHUB_USERNAME` | `haint21` |
| `DOCKERHUB_TOKEN` | Docker Hub access token có quyền push/pull hai repository image |
| `AZURE_HOST` | `4.240.88.111` |
| `AZURE_USERNAME` | `hai-thanh` |
| `AZURE_SSH_KEY` | Nội dung private key dùng SSH vào VM; dùng key dành cho deploy, không có passphrase |
| `AZURE_KNOWN_HOSTS` | Dòng host key của VM đã xác minh như hướng dẫn bên dưới |
| `LETSENCRYPT_EMAIL` | Email của bạn để đăng ký tài khoản Let's Encrypt |

Nếu SSH không dùng cổng 22, thêm **Repository variable** `AZURE_SSH_PORT`.
Không đưa private key, token hoặc `.env` vào Git.

### Lấy và kiểm tra SSH host key

Trên VM đang kết nối bằng phiên SSH tin cậy, xem fingerprint:

```bash
sudo ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub
```

Trên máy của bạn, thu thập host key rồi so sánh fingerprint với VM:

```bash
ssh-keyscan -t ed25519 4.240.88.111 > azure-known-hosts
ssh-keygen -lf azure-known-hosts
```

Sau khi fingerprint khớp, đặt nội dung file `azure-known-hosts` vào secret `AZURE_KNOWN_HOSTS`.
Nếu dùng cổng SSH khác, thêm `-p PORT` vào lệnh `ssh-keyscan` và cấu hình `AZURE_SSH_PORT` tương ứng.
Workflow yêu cầu host key đã lưu; khi Azure host key thay đổi hợp lệ, cập nhật secret sau khi xác minh lại.

## Chuẩn bị VM một lần

- VM có Docker Engine, Docker Compose v2, Bash, curl, flock và cron.
- User `hai-thanh` ghi được thư mục `~/restaurant` và chạy được `sudo -n docker ...`,
  `sudo -n bash ...`, `sudo -n tee ...`, `sudo -n chmod ...` mà không hỏi mật khẩu.
- `~/restaurant/.env` chứa các biến bắt buộc của Compose, gồm khóa ký JWT hiện có.
  Workflow giữ nguyên file này; không đưa nội dung file vào log GitHub.
- Giữ thư mục dự án là `~/restaurant` để dùng lại các volume `restaurant_sql_data`,
  `restaurant_ai_config`, `restaurant_letsencrypt` và `restaurant_certbot_www`.
- `donghai.centralindia.cloudapp.azure.com` trỏ đúng Public IP của VM.
- Azure NSG/firewall cho phép HTTP 80 và HTTPS 443 từ Internet, cùng SSH từ GitHub runner.
  Runner GitHub-hosted có IP thay đổi, nên rule SSH chỉ cho IP máy cá nhân sẽ không đủ cho workflow.

Kiểm tra từ phiên SSH hiện tại:

```bash
cd ~/restaurant
test -f .env
sudo -n docker compose version
```

Sau khi thêm các secrets và đưa các file mới vào `main`, chạy workflow.
Lần đầu workflow sẽ tạo chứng chỉ trên VM. Những lần sau dùng lại chứng chỉ và chỉ gia hạn khi cần.
Lịch gia hạn được quản lý tại `/etc/cron.d/restaurant-cert-renew`; không cần thêm cron thủ công như hướng dẫn cũ.
Nếu đã thêm lịch gia hạn thủ công, bỏ dòng trùng đó khỏi root crontab khi chuyển sang workflow.

## Cập nhật và kiểm tra

- Mỗi push lên `main` chạy lại toàn bộ pipeline; VM dùng tag SHA, không phụ thuộc giá trị `latest` lúc pull.
- Frontend/backend được thay tại chỗ trên một VM nên có thể gián đoạn ngắn trong lúc khởi động.
- Deployment không gọi `down`, không xóa volume, không chép `.env` và không cập nhật image SQL Server đang chạy.
- Backend vẫn chạy migrate/seed theo các cờ đang có trong Compose. Database đích phải là database Docker riêng đã cấu hình.
- Nếu test, xin chứng chỉ, kiểm tra Nginx hoặc kiểm tra HTTPS/API thất bại, workflow báo lỗi.
  Workflow không tự rollback ứng dụng hoặc database; giữ tag SHA trước đó để chủ động chọn lại khi cần.

Chạy lại riêng kiểm tra/gia hạn trên VM:

```bash
cd ~/restaurant
sudo docker compose run --rm --no-deps certbot renew --dry-run
sudo bash deploy/renew-certificates.sh
```

Khóa riêng và dữ liệu chứng chỉ nằm trong volume `letsencrypt`, không nằm trong image.
