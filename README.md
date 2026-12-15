# LanShare

Gửi file giữa laptop Windows và điện thoại Android trong cùng mạng (LAN hoặc Wi-Fi). Không cần internet, không tài khoản, không thư viện ngoài.

## Dùng

1. Mở app trên cả hai máy. Mỗi máy hiện IP và **PIN nhận file** của nó.
2. Ở máy gửi: bấm **Tìm** (hoặc nhập IP), nhập PIN **của máy nhận**, rồi chọn file. Laptop kéo thả được. Điện thoại hiện sẵn thư viện ảnh/video (sau khi bạn cấp quyền), giữ một ảnh rồi kéo để chọn nhiều, có nút **File khác** và nhận file từ menu **Chia sẻ**; luôn hỏi lại trước khi gửi.
3. File nhận được nằm trong `Downloads\LanShare` (laptop) và `Download/LanShare` (điện thoại).

## Trên Windows

- Lần chạy đầu app hỏi có muốn **cài vào máy** (`%LOCALAPPDATA%\Programs\LanShare`), tạo lối tắt và **mở tường lửa** (chỉ cho máy trong mạng nội bộ, cần quyền quản trị). Mở lại bằng nút **Cài đặt...**
- Nếu tường lửa đang chặn, app hiện nút đỏ để mở.
- Xem file đã nhận ngay trong app, chọn thư mục lưu (tạo mới được).
- **Đổi PIN** thủ công hoặc tự đổi sau 10 phút / 1 giờ / 1 ngày / mỗi lần mở app. PIN đổi thì máy gửi phải nhập PIN mới.
- Giao diện sáng, tối hoặc theo hệ thống (ô chọn cạnh nút **Cài đặt...**).
- Gỡ: xoá thư mục cài và các lối tắt.

## Trên Android

- Đổi PIN thủ công hoặc theo giờ, giống bản Windows (chỉ đổi theo giờ khi app đang mở).
- Nút **Giao diện**: theo hệ thống, sáng hoặc tối.

## Thiết bị đã lưu

Lần đầu gửi, nhập PIN của máy nhận. Sau đó hai máy nhớ nhau **cả hai chiều**: chọn thiết bị rồi gửi, không cần PIN, kể cả khi PIN đã đổi. Nút **Tìm** tự cập nhật IP mới. Bỏ lưu: nút **Quên** (Windows) hoặc giữ tên thiết bị (Android).

## Tính năng khác

- **Chạy nền:** Windows nằm ở khay hệ thống (có thể khởi động cùng máy); Android có thông báo thường trực, tắt được bằng **Nhận nền**.
- **Menu chuột phải** (Windows 11: *Show more options*) > *Send to* > *Gửi tới điện thoại*.
- **Thư mục:** kéo thả hoặc nút **Gửi thư mục**, giữ nguyên cấu trúc (bỏ qua thư mục trống).
- **Dán để gửi** (Windows): bấm nút rồi Ctrl+V chữ, file, thư mục hoặc ảnh chụp màn hình; kéo thả cũng được.
- **Văn bản/đường link:** vào thẳng clipboard máy nhận. Android còn nhận link từ menu Chia sẻ.
- **Ảnh chưa gửi:** chọn mọi ảnh/video chưa từng gửi tới thiết bị đang chọn.
- Tiến độ có tốc độ, thời gian còn lại và nút **Huỷ**.

## Gửi khi không cùng mạng (Tailscale)

[Tailscale](https://tailscale.com/download) tạo một mạng riêng giữa các máy của bạn qua internet; LanShare dùng nó như mạng nội bộ. Gói cá nhân miễn phí.

1. **Khi còn ở cùng mạng**, gửi thử một file giữa hai máy bằng PIN để chúng lưu nhau.
2. Cài Tailscale trên laptop và điện thoại, đăng nhập **cùng một tài khoản**, bật lên ở cả hai.
3. Xem IP Tailscale (dạng `100.x.y.z`) của máy nhận trong app Tailscale.
4. Trên máy gửi, chọn thiết bị đã lưu rồi **thay ô IP bằng IP Tailscale**, gửi như thường, không cần PIN.

Lưu ý:

- Nút **Tìm** và quét QR không dùng được qua Tailscale, phải nhập IP.
- Muốn gửi cả hai chiều thì app bên nhận phải đang chạy.
- Về lại cùng mạng, bấm **Tìm** để cập nhật lại IP nội bộ.
- Laptop gửi sang điện thoại được mà chiều ngược lại không được thì thường là do tường lửa Windows đang chặn địa chỉ `100.x`.

## Quét mã QR: ghép đôi, tải app hoặc dùng web

Bấm **Mã QR** trên laptop rồi quét (cùng mạng):

- **iPhone:** Safari vào thẳng trang gửi nhận.
- **Android:** chọn **Mở app**, **Tải app (APK)** hoặc **Dùng bản web**. Nút **Quét QR** trong app thì ghép đôi luôn.

Đóng cửa sổ là tắt trang, trừ khi tick **Giữ web luôn bật** (địa chỉ web không đổi, **Đổi mã** để thu hồi). Trang web dùng HTTP thường, **không mã hoá**; chỉ dùng ở mạng tin cậy.

Trong cửa sổ chính, chọn thiết bị **Trình duyệt (web)** thì gửi file, kéo thả, chuột phải *Gửi tới điện thoại*, **Ctrl+Alt+V** đều đưa lên trang web. App tự chọn đích này khi có điện thoại mở trang.

### Phím tắt trên iPhone (app Shortcuts)

Trong cửa sổ Mã QR, tick **Giữ web luôn bật**, bấm **Chép địa chỉ** (dưới đây gọi là `ĐỊA_CHỈ`, có dấu `/` ở cuối). Nếu IP laptop đổi thì sửa lại địa chỉ trong Phím tắt.

- **Gửi sang laptop** (hiện trong menu Chia sẻ): bật *Show in Share Sheet* → *Repeat with Each* (Shortcut Input) → *Get Contents of URL*: `ĐỊA_CHỈup`, Method **POST**, Request Body **File** = *Repeat Item*.
- **Gửi clipboard:** *Get Clipboard* → *Get Contents of URL*: `ĐỊA_CHỈtext`, POST, Request Body **File** = *Clipboard*.
- **Lấy chữ từ laptop:** *Get Contents of URL*: `ĐỊA_CHỈnote` → *Copy to Clipboard*.

 Trang dùng HTTP thường, **không mã hoá**, chỉ dùng ở mạng tin cậy. iPhone không nhận được khi trang đã đóng.

## Từ bản 6.0

- **Gửi tiếp:** đứt mạng thì tự thử lại và gửi tiếp từ chỗ dở (file dở dang giữ tối đa 7 ngày).
- **Ghép đôi bằng QR:** bấm **Mã QR** trên laptop, bấm **Quét QR** trong app điện thoại rồi xác nhận. PIN không đi qua mạng khi quét.
- **Duyệt điện thoại:** bật **Cài đặt > Cho laptop duyệt ảnh** trên điện thoại, rồi bấm **Duyệt điện thoại** trên laptop (1000 mục mới nhất).
- **Hỏi trước khi nhận:** bật trong cài đặt của máy nhận.
- **Ctrl+Alt+V** (Windows): gửi ngay clipboard tới máy đang chọn. Đổi hoặc tắt phím trong **Cài đặt...**
- **Chuột phải** vào file hay thư mục > *Gửi tới điện thoại* (Windows 11: trong *Show more options*).
- **Mở nhanh:** bấm thông báo đã nhận để mở file; văn bản có đường link thì mở được bằng trình duyệt.
- **Ô cài đặt nhanh** (Android): thêm ô *LanShare clipboard* vào thanh cài đặt nhanh để gửi clipboard tới máy đang chọn.
- **Ngôn ngữ:** Tiếng Việt hoặc English, chọn trong phần cài đặt của mỗi app. Bảng dịch ở `test/i18n.py`.
- **Cập nhật/gỡ:** trong **Cài đặt...** có *Gửi bản cập nhật sang điện thoại* và *Gỡ cài đặt*.

## Bảo mật

Dữ liệu được mã hoá (ECDH P-256, AES-256, HMAC-SHA256). Mã hoá chống **nghe lén**; lần ghép đôi đầu tiên không chống được kẻ chủ động giả làm máy nhận, nên hãy ghép đôi ở mạng tin cậy. Máy đã lưu gửi được mà không cần duyệt — hãy **Quên** máy không còn dùng.

Cả hai máy phải dùng cùng bản 6.0 trở lên. Android 10 trở lên.

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Kết quả ở `dist/`. Thử giao thức: `powershell -ExecutionPolicy Bypass -File test\interop.ps1`.

APK được ký bằng `%USERPROFILE%\.android\debug.keystore`. Giữ bản sao file này, mất nó thì bản mới không cài đè được.
