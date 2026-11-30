# Build server trên GitHub

Workflow `Build and deploy KLTN server` dùng Ubuntu của GitHub. Không cần bật PC,
Docker Desktop hoặc `C:\actions-runner\run.cmd`.

## Chuẩn bị một lần

Trong repo → Settings → Secrets and variables → Actions:

Repository secrets:

- `UNITY_LICENSE`: toàn bộ nội dung `Unity_lic.ulf`.
- `UNITY_EMAIL`: email Unity ID có license đó.
- `UNITY_PASSWORD`: mật khẩu Unity ID (tài khoản Google cần đặt mật khẩu Unity riêng).
- `EDGEGAP_API_TOKEN`, `EDGEGAP_REGISTRY_USERNAME`, `EDGEGAP_REGISTRY_PASSWORD`:
  dùng các secret Edgegap đã cấu hình.

Repository variables: giữ `EDGEGAP_APP_NAME`, `EDGEGAP_IMAGE_REPOSITORY`,
`EDGEGAP_REGISTRY_IMAGE_NAME`, `EDGEGAP_ALLOCATOR_READY=true` đang dùng.
`UNITY_EDITOR_PATH` không còn được workflow cloud sử dụng.

## Lần chạy đầu

1. Commit và push các thay đổi workflow/script này lên `main`.
2. Mở GitHub → Actions → Build and deploy KLTN server → Run workflow.
3. Chọn `main`, giữ **build_only được tick**, để trống **deploy_existing**.
4. Run workflow. Chờ build Unity và Docker smoke test đều xanh.

Lần thử này không push image, không gọi release Edgegap và không thay server hiện tại.
Log Unity nằm trong bước **Build Linux Dedicated Server**; log container nằm trong
artifact `server-logs-…`. Nếu lỗi activation, sửa license/credentials trước khi deploy.
Không đưa license, mật khẩu hay log chứa thông tin tài khoản lên issue/chat công khai.

## Đưa code mới lên Edgegap

Run workflow lần nữa: **bỏ tick build_only**, để trống **deploy_existing**.
Workflow build commit được chọn, smoke test, push image, rồi thay version Edgegap.
Trong lúc thay, deployment cũ bị dừng; người đang chơi sẽ mất kết nối.

Scene Server vẫn là `ServerBootstrap` → `GameScene` trong `ServerBuild.BuildLinux`.
Phiên bản Unity lấy từ `ProjectSettings/ProjectVersion.txt`; build dùng GameCI image
`unityci/editor:ubuntu-<version>-linux-il2cpp-3` có module Linux Server.
Nếu nâng Unity, cần kiểm tra GameCI đã phát hành image cho phiên bản mới.
Cache `Library` riêng cho Linux Server; lần đầu có thể lâu hơn những lần sau.

Dockerfile tải gói Ubuntu từ mirror `mirrors.edge.kernel.org` qua HTTPS với retry
và timeout; APT vẫn xác minh chữ ký Ubuntu. CA bundle được lấy từ
image Alpine chính thức để bootstrap TLS trước khi cài `ca-certificates` của Ubuntu.
Nếu không tải được package index, build dừng ngay thay vì tiếp tục với index thiếu.

## Chạy lại khi release lỗi sau bước push

Không build lại cùng tag đã push. Chọn **bỏ tick build_only**, điền tag đã push
(ví dụ `sha-188fd31aaddf`) vào **deploy_existing**. Workflow bỏ qua Unity/build/push,
chạy kiểm tra và release lại image đó. Nếu Edgegap báo chưa sẵn sàng, xem log bước
release trước khi thử lại; script có thể để app bị disable để chặn ghép trận vào bản lỗi.

## Chi phí

Runner và artifact/cache chịu hạn mức tài khoản GitHub. Kiểm tra Billing trước khi
chạy nhiều lần; đặt ngân sách chặn vượt mức nếu cần. Unity build trên cloud có thể
chậm hơn máy cá nhân, nhất là khi chưa có cache.

Tài liệu: https://game.ci/docs/github/activation/ và https://game.ci/docs/github/builder/.
