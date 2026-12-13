# LanShare

Gửi file giữa laptop Windows và điện thoại Android trong cùng mạng (LAN hoặc Wi-Fi). Không cần internet, không tài khoản, không thư viện ngoài.

## Dùng

1. Mở app trên cả hai máy. Mỗi máy hiện IP và **PIN nhận file** của nó.
2. Ở máy gửi: bấm **Tìm** (hoặc nhập IP), nhập PIN **của máy nhận**, rồi chọn file. Laptop kéo thả được. Điện thoại hiện sẵn thư viện ảnh/video (sau khi bạn cấp quyền), có nút **File khác** và nhận file từ menu **Chia sẻ**; luôn hỏi lại trước khi gửi.
3. File nhận được nằm trong `Downloads\LanShare` (laptop) và `Download/LanShare` (điện thoại).

## Không tìm thấy laptop?

Windows có thể đã âm thầm chặn app. Chạy `allow-firewall.ps1` (nằm cạnh `LanShare.exe`) bằng quyền Administrator:

```powershell
Start-Process powershell -Verb RunAs -ArgumentList "-ExecutionPolicy Bypass -File `"$PWD\allow-firewall.ps1`""
```

## Giới hạn

- Điện thoại chỉ nhận file khi app đang mở trên màn hình.
- Android 10 trở lên.
- PIN chỉ chặn gửi nhầm/gửi bậy; dữ liệu **không mã hoá**. Chỉ dùng trên mạng nhà hoặc mạng tin cậy.

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Kết quả ở `dist/`. Thử giao thức: `powershell -ExecutionPolicy Bypass -File test\interop.ps1`.
