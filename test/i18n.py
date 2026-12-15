"""Bảng dịch Việt -> Anh cho cả hai app.

python test/i18n.py          sinh lại windows/L.cs và android/.../Lang.java, bọc các chuỗi chưa bọc
python test/i18n.py --check  báo chuỗi tiếng Việt chưa có bản dịch (thoát mã 1 nếu có)
"""
import glob
import re
import sys

TEXT = """
Không tự đổi|Never
Mỗi lần mở app|Every app start
10 phút|10 minutes
1 giờ|1 hour
1 ngày|1 day
Theo hệ thống|Follow system
Sáng|Light
Tối|Dark
Cài đặt|Settings
Lịch sử|History
MÁY NÀY|THIS DEVICE
Đổi PIN|New PIN
Đã đổi PIN|PIN changed
GỬI ĐẾN|SEND TO
⌗ Quét QR|⌗ Scan QR
IP máy nhận|Receiver IP
PIN (lần đầu)|PIN (first time)
Tìm|Find
Tất cả|All
Ảnh|Photos
Video|Videos
Chưa gửi|Unsent
Chọn hết|Select all
Cho phép truy cập|Allow access
Huỷ|Cancel
File khác|Files
Văn bản|Text
Gửi|Send
Tự đổi PIN: |Auto PIN:
Nhận nền: |Background:
Bật|On
Tắt|Off
Quên |Forget
Hai máy sẽ phải nhập PIN lại.|Both devices will need the PIN again.
Quên|Forget
Lỗi: |Error:
Chọn ảnh|Pick photos
Gửi |Send
 file| file(s)
Bỏ chọn|Clear
Chưa có gì|Nothing yet
Đóng|Close
Tự đổi PIN|Auto PIN
Giao diện: |Appearance:
Hỏi trước khi nhận: |Ask before receiving:
Cho laptop duyệt ảnh: |Let laptop browse photos:
Phiên bản |Version
Từ giờ sẽ hỏi trước khi nhận|Will ask before receiving from now on
Nhận luôn, không hỏi|Receiving without asking
Đã tắt cho laptop duyệt ảnh|Photo browsing turned off
Cho laptop duyệt ảnh?|Let the laptop browse photos?
Máy đã ghép đôi sẽ xem và tải được toàn bộ ảnh, video trên điện thoại này |Paired devices will be able to view and download every photo and video on this phone
mà không cần bạn bấm gì. Hãy tắt khi không dùng.|without you tapping anything. Turn it off when not needed.
Laptop đã ghép đôi có thể duyệt ảnh|Paired laptop can now browse photos
Từ chối|Decline
Liên kết ghép đôi không hợp lệ|Invalid pairing link
Ghép đôi?|Pair?
Ghép đôi với máy tại |Pair with the device at
. Sau đó hai máy gửi file cho nhau không cần PIN.\\n\\n|. Afterwards the two devices can send files without a PIN.\\n\\n
Chỉ đồng ý nếu bạn vừa quét mã trên máy của mình.|Only accept if you just scanned a code on your own computer.
Ghép đôi|Pair
Giao diện|Appearance
Bật nhận nền?|Turn background receiving on?
Tắt nhận nền?|Turn background receiving off?
App nhận được file cả khi không mở, kèm một thông báo thường trực.|The app receives files even when closed, with a persistent notification.
App chỉ nhận file khi đang mở.|The app only receives files while open.
Nội dung sẽ vào clipboard máy nhận|Goes to the receiver's clipboard
Gửi văn bản|Send text
Văn bản quá dài|Text is too long
Chọn thiết bị đã lưu, hoặc nhập IP và PIN của máy nhận|Pick a saved device, or enter the receiver's IP and PIN
Không còn ảnh nào chưa gửi tới |Nothing left to send to
Đã chọn |Selected
 mục chưa gửi tới | unsent item(s) for
Chọn một thiết bị đã lưu trước (gửi lần đầu bằng PIN để lưu)|Pick a saved device first (send once with the PIN to save it)
Máy nhận: |Receiver:
MÁY NÀY  •  |THIS DEVICE  •
Lỗi đọc thư viện: |Cannot read gallery:
Cho phép LanShare xem ảnh và video để hiện thư viện tại đây.\\nKhông có gì được gửi khi bạn chưa bấm Gửi.|Allow LanShare to see photos and videos to show them here.\\nNothing is sent until you tap Send.
Chưa có ảnh hay video nào|No photos or videos yet
Đang chỉ thấy một phần thư viện. Cấp quyền đầy đủ trong Cài đặt > Ứng dụng > LanShare.|Only part of the gallery is visible. Grant full access in Settings > Apps > LanShare.
Mẹo: giữ một ảnh rồi kéo để chọn nhiều|Tip: hold a photo and drag to select many
Trạng thái|Status
Đã nhận|Received
Không nhận file được: |Cannot receive files:
Máy khác sẽ không tự tìm thấy máy này: |Others won't discover this device:
PIN đã tự đổi|PIN changed automatically
Sẵn sàng nhận file|Ready to receive
Tắt nhận nền|Stop background
%s %d%% · %s/s · còn %d:%02d|%s %d%% · %s/s · %d:%02d left
Đã gửi văn bản|Text sent
Đã gửi |Sent
Đã huỷ sau |Cancelled after
 mục| item(s)
Không đọc được kích thước |Cannot read the size of
Mất kết nối, thử lại lần |Connection lost, retry
Đã huỷ|Cancelled
Đã ghép đôi với máy |Paired with
Không ghép đôi được: |Pairing failed:
Không tạo được file|Cannot create the file
Không còn file này|This file no longer exists
Không đọc được |Cannot read
một đoạn văn bản|a piece of text
 muốn gửi | wants to send
Máy đã ghép đôi đang xem thư viện ảnh|A paired device is browsing your photos
Nhận|Accept
Nhận file?|Accept files?
Có bản LanShare |LanShare update
. Cài ngay?|. Install now?
Cài|Install
Chạm để cài|Tap to install
Đã ghép đôi với |Paired with
Đã ghép đôi|Paired
 đã xem thư viện ảnh| browsed your photos
Đã nhận |Received
Đã nhận từ |Received from
Đã huỷ nhận|Receiving cancelled
Văn bản từ |Text from
 đã vào clipboard: | copied to clipboard:
 (đã chép)| (copied)
Đang tìm...|Searching...
Thấy |Found
Không thấy máy nào. Hãy mở app bên kia, hoặc nhập IP bằng tay.|No device found. Open the app on the other side, or type its IP.
Nhập PIN của |Enter the PIN of
 (chỉ cần lần đầu)| (first time only)
Máy nhận đã khoá do sai PIN nhiều lần, hãy đổi PIN bên đó|The receiver locked after wrong PINs; change the PIN there
 đã từ chối nhận| declined
 chưa cho phép việc này| has not allowed this
chưa cho phép|has not allowed
Máy nhận trả lời lạ|Unexpected reply from the receiver
File bị thay đổi trong lúc gửi|The file changed while sending
Kết nối lạ hoặc máy gửi khác phiên bản|Unknown connection, or the sender runs another version
 chưa được lưu, cần nhập PIN bên máy gửi| is not saved yet; enter the PIN on the sender
Đã khoá do sai PIN nhiều lần, hãy đổi PIN|Locked after wrong PINs; change the PIN
Có máy gửi sai PIN|A device sent a wrong PIN
Dữ liệu không hợp lệ|Invalid data
 muốn duyệt ảnh nhưng chưa được cho phép| wants to browse photos but is not allowed
Đã từ chối file từ |Declined files from
Không đọc được: |Cannot read:
File bị thay đổi|The file changed
Dữ liệu bị sửa trên đường truyền|Data was tampered with in transit
Đưa mã QR trên laptop vào khung hình|Point the camera at the QR code on the laptop
Cần quyền máy ảnh để quét mã|Camera permission is needed to scan
không có máy ảnh sau|no back camera
Không mở được máy ảnh: |Cannot open the camera:
Đây không phải mã ghép đôi của LanShare|This is not a LanShare pairing code
Từ chối (|Decline (
Ảnh và video trên điện thoại|Photos and videos on the phone
Tải về|Download
Tải lại|Reload
Điện thoại chưa cho phép: mở LanShare trên điện thoại > Cài đặt > bật \\"Cho laptop duyệt ảnh\\"|Not allowed yet: open LanShare on the phone > Settings > turn on \\"Let laptop browse photos\\"
Đang lấy danh sách...|Loading the list...
 mục mới nhất · Ctrl+A chọn hết, bấm đúp để tải| newest items · Ctrl+A selects all, double-click downloads
Đang tải |Downloading
Đã tải |Downloaded
 file vào | file(s) to
Tải được |Downloaded
Một bản LanShare khác đang chạy:\\n|Another LanShare is running:\\n
\\n\\nThoát bản đó và mở bản này?|\\n\\nQuit it and open this one?
FILE ĐÃ NHẬN|RECEIVED FILES
Chọn thư mục lưu...|Save folder...
Mở thư mục|Open folder
Xem dạng danh sách|List view
Duyệt điện thoại|Browse phone
Tên|Name
Dung lượng|Size
Ngày nhận|Received
Chưa có file nào.\\nFile nhận từ điện thoại sẽ hiện ở đây.|No files yet.\\nFiles from your phone appear here.
PIN nhận file|Receiving PIN
Mã QR|QR code
Chọn file để gửi|Choose files to send
Gửi thư mục|Send folder
Dán để gửi|Paste & send
Kéo thả file hoặc thư mục vào đây|Drop files or folders here
Tường lửa đang chặn - bấm để mở|Firewall is blocking - click to allow
Cài đặt...|Settings...
Mở|Open
Hiện trong thư mục|Show in folder
Gửi tới điện thoại|Send to phone
Mở LanShare|Open LanShare
Thoát|Quit
?\\nHai máy sẽ phải nhập PIN lại.|?\\nBoth devices will need the PIN again.
Chọn thư mục để gửi|Choose a folder to send
Xem dạng lưới|Grid view
Đã mở tường lửa cho LanShare|Firewall now allows LanShare
Chưa mở được tường lửa|Could not change the firewall
LanShare vẫn đang chạy|LanShare is still running
Bấm đúp biểu tượng ở khay để mở lại.|Double-click the tray icon to reopen.
 đang bị phần mềm khác dùng| is used by another program
Thiết bị mới...|New device...
Chọn nơi lưu file nhận được (bấm \\"Make New Folder\\" để tạo thư mục mới)|Choose where to save received files (\\"Make New Folder\\" creates one)
Không mở được thư mục lưu: |Cannot open the save folder:
Thư mục|Folder
Đây là file chạy được. Chỉ mở nếu bạn chắc chắn nó an toàn.\\n\\nVẫn mở?|This is a program. Open it only if you are sure it is safe.\\n\\nOpen anyway?
Không mở được: |Cannot open:
Không có file nào để gửi (thư mục trống?)|Nothing to send (empty folder?)
Không gửi được|Cannot send
Văn bản quá dài (tối đa 1 MB)|Text is too long (1 MB max)
Không có gì để gửi|Nothing to send
Clipboard đang trống|The clipboard is empty
Không đọc được clipboard: |Cannot read the clipboard:
Bản này không kèm APK|This build has no APK inside
Máy chưa vào mạng|Not connected to a network
Chọn điện thoại đã lưu trong danh sách trước|Pick a saved phone from the list first
Chưa chọn máy nhận|No receiver selected
Gửi đến: |Send to:
Chọn máy nhận ở cửa sổ chính trước|Pick a receiver in the main window first
Chưa có gì để gửi|Nothing to send yet
Đã gửi|Sent
Gửi không thành công|Sending failed
/s · còn |/s · left
 đã vào clipboard| copied to clipboard
Không chép được vào clipboard: |Cannot copy to clipboard:
Không thấy máy nào. Hãy mở app bên kia.|No device found. Open the app on the other side.
<h2>Ghép đôi LanShare</h2><p><a id=a style='display:inline-block;background:#0e8f3a;color:#fff;padding:16px 28px;|<h2>Pair with LanShare</h2><p><a id=a style='display:inline-block;background:#0e8f3a;color:#fff;padding:16px 28px;
border-radius:12px;text-decoration:none;font-size:20px'>Mở LanShare để ghép đôi</a></p>|border-radius:12px;text-decoration:none;font-size:20px'>Open LanShare to pair</a></p>
<p style=color:#777>Cần cài LanShare trên điện thoại trước.</p>|<p style=color:#777>Install LanShare on the phone first.</p>
Ghép đôi bằng mã QR|Pair with a QR code
Trên điện thoại: mở LanShare, bấm \\"Quét QR\\"\\nrồi xác nhận ghép đôi.\\n(Quét bằng camera thường cũng được.)|On the phone: open LanShare, tap \\"Scan QR\\"\\nand confirm.\\n(The normal camera app works too.)
Chỉ cho người bạn tin cậy quét mã này.|Only let people you trust scan this code.
Không mở được trang ghép đôi: |Cannot open the pairing page:
Bấm Ctrl+V để dán chữ, file, thư mục hoặc ảnh chụp màn hình|Press Ctrl+V to paste text, files, folders or a screenshot
File đính kèm (chọn rồi bấm Delete để bỏ)|Attachments (select and press Delete to remove)
  (thư mục)|  (folder)
Dán|Paste
Xoá hết|Clear all
Clipboard đang trống hoặc không phải chữ, file, ảnh|The clipboard has no text, files or image
Không kết nối được tới |Cannot connect to
Máy này không hỗ trợ duyệt|This device cannot be browsed
Đứt kết nối|Connection lost
Nội dung quá dài cho mã QR|Too long for a QR code
Gửi tới điện thoại (LanShare).lnk|Send to phone (LanShare).lnk
Cài đặt LanShare|LanShare settings
Cài vào máy này|Install on this computer
Đã cài vào máy này|Installed on this computer
Tạo lối tắt ngoài Desktop|Desktop shortcut
Thêm vào Start menu|Add to Start menu
Thêm \\"Gửi tới điện thoại\\" vào menu chuột phải|Add \\"Send to phone\\" to the right-click menu
Khởi động cùng Windows (nằm ở khay hệ thống)|Start with Windows (in the tray)
Đóng cửa sổ thì vẫn chạy ở khay để nhận file|Keep receiving in the tray when closed
Cho phép LanShare qua tường lửa (chỉ máy trong mạng nội bộ)|Allow LanShare through the firewall (local network only)
Windows sẽ hỏi quyền quản trị, hãy bấm Yes.|Windows will ask for administrator rights; click Yes.
Hỏi trước khi nhận file|Ask before receiving files
Phím tắt gửi clipboard|Send-clipboard shortcut
Bấm vào ô rồi nhấn tổ hợp mới, Delete để tắt|Click the box, press a new combination; Delete turns it off
Gửi bản cập nhật sang điện thoại|Send update to phone
Gỡ cài đặt...|Uninstall...
Thực hiện|Apply
Bỏ qua|Skip
Không chép được app vào máy: |Cannot copy the app:
\\nNếu LanShare bản cũ đang mở, hãy thoát nó rồi thử lại.|\\nIf an old LanShare is running, quit it and try again.
Lối tắt Desktop|Desktop shortcut
Start menu|Start menu
Khởi động cùng Windows|Start with Windows
Chạy ở khay|Tray mode
Hỏi trước khi nhận|Ask before receiving
Menu chuột phải|Right-click menu
Danh sách ứng dụng|Apps list
Một số mục chưa làm được:\\n\\n|Some items failed:\\n\\n
Chưa mở được tường lửa. Bạn có thể bấm lại trong app.|Could not change the firewall. You can retry in the app.
Gỡ LanShare khỏi máy này?\\n\\nFile đã nhận và danh sách thiết bị đã lưu được giữ lại.|Uninstall LanShare?\\n\\nReceived files and saved devices are kept.
Lối tắt|Shortcuts
Tường lửa (cần quyền quản trị)|Firewall (needs administrator)
Xoá app|Remove app
Đã gỡ LanShare.|LanShare was uninstalled.
Bấm để mở|Click to open
Bấm để mở liên kết|Click to open the link
Chạm để mở|Tap to open
Mở liên kết|Open link
Gửi clipboard|Send clipboard
Chọn ảnh hoặc file|Choose photos or files
Gửi sang laptop|Send to the laptop
Gửi chữ|Send text
Dán hoặc gõ chữ, đường link|Paste or type text or a link
Đã gửi chữ sang laptop|Text sent to the laptop
Đang gửi |Sending
Từ laptop|From the laptop
Chưa có gì từ laptop|Nothing from the laptop yet
Chép|Copy
Đã chép|Copied
Xem|View
Nhấn giữ ảnh để lưu vào Ảnh|Touch and hold a photo to save it
Laptop đã từ chối nhận|The laptop declined
Mất kết nối với laptop. Mở lại cửa sổ iPhone trên laptop rồi quét lại mã.|Lost the laptop. Reopen the iPhone window on the laptop and scan again.
Quét bằng camera iPhone, cùng mạng với laptop|Scan with the iPhone camera, on the same network
File cho iPhone tải (kéo thả vào đây)|Files for the iPhone (drop here)
Thêm file|Add files
Bỏ|Remove
Chữ cho iPhone|Text for the iPhone
Đóng cửa sổ là ngắt. Kết nối này không mã hoá, chỉ dùng ở mạng tin cậy.|Closing this window disconnects. This link is not encrypted; use trusted networks only.
Không mở được trang web cho iPhone: |Cannot start the iPhone web page:
Xoá hết|Clear all
Mở liên kết|Open link
Có nội dung mới từ laptop|New from the laptop
Giữ bật cả khi đóng cửa sổ|Keep on after closing the window
Đổi mã|New code
Chép địa chỉ|Copy address
Luôn bật: ai lấy được địa chỉ này đều gửi và tải được. Kết nối không mã hoá, chỉ dùng ở mạng tin cậy.|Always on: anyone with this address can send and download. Not encrypted; use trusted networks only.
iPhone đang mở trang|The iPhone has the page open
Đã đưa sang trang iPhone: |Put on the iPhone page:
iPhone chưa mở trang, mở trang trên iPhone để tải|The iPhone has not opened the page yet
Mở app LanShare|Open the LanShare app
Tải app (APK)|Download the app (APK)
Dùng bản web|Use the web version
Máy này chưa cài app. Tải app bên dưới, hoặc dùng bản web.|The app is not installed. Download it below, or use the web version.
Cài xong thì quét lại mã để ghép đôi. Android sẽ hỏi quyền cài từ trình duyệt.|After installing, scan again to pair. Android will ask to allow installs from the browser.
Hãy quét lại mã QR trên laptop.|Scan the QR code on the laptop again.
Quét bằng camera điện thoại, cùng mạng với laptop.\\nAndroid đã cài app: dùng nút \\"Quét QR\\" trong app.|Scan with the phone camera, on the same network.\\nAndroid with the app: use \\"Scan QR\\" in the app.
Giữ web luôn bật|Keep the web page always on
Xoá file đã đưa lên web|Remove files from the web page
Luôn bật: ai lấy được địa chỉ web đều gửi và tải được. Chỉ cho người bạn tin cậy quét, chỉ dùng ở mạng tin cậy.|Always on: anyone with the web address can send and download. Trusted people and networks only.
Chỉ cho người bạn tin cậy quét. Web không mã hoá. Đóng cửa sổ là ngắt web và tải app.|Only let people you trust scan. The web page is not encrypted. Closing this window stops it.
Điện thoại đang mở trang web|A phone has the web page open
Trình duyệt (web)|Browser (web)
Đã đưa lên trang web: |Put on the web page:
Chưa có điện thoại nào mở trang web để tải|No phone has the web page open yet
Đã chọn Trình duyệt (web) làm đích gửi|Browser (web) is now the destination
Nếu đang dùng bản web, chọn \\"Trình duyệt (web)\\" trong danh sách thiết bị|If you use the web version, pick \\"Browser (web)\\" in the device list
Mất kết nối với laptop. Mở lại cửa sổ Mã QR trên laptop rồi quét lại mã.|Lost the laptop. Reopen the QR window on the laptop and scan again.
Không mở được trang web: |Cannot start the web page:
Chọn ảnh hoặc video từ máy này.\\nKhông có gì được gửi khi bạn chưa bấm Gửi.|Pick photos or videos from this device.\\nNothing is sent until you tap Send.
Đã kết nối|Connected
Đã gỡ, trừ:\\n\\n|Uninstalled, except:\\n\\n
"""

PAIRS = dict(line.split('|', 1) for line in TEXT.strip('\n').split('\n'))
TOKEN = re.compile(r'//[^\n]*|/\*.*?\*/|@"(?:[^"]|"")*"|"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\])\'', re.S)
JAVA = 'android/src/vn/spduy/lanshare/'
# Mảng hằng trong Java được dịch lúc dùng, không bọc lúc khai báo
SKIP_LINES = ('String[] INTERVAL_NAMES', 'String[] THEMES', 'const string SendToName', 'static readonly string[] IntervalNames')


def files():
    return [f.replace('\\', '/') for f in sorted(glob.glob('windows/*.cs') + glob.glob(JAVA + '*.java'))
            if not f.replace('\\', '/').endswith(('/L.cs', '/Lang.java'))]


def visit(source, on_literal):
    """Gọi on_literal(match) cho mỗi chuỗi nằm ngoài chú thích."""
    def one(match):
        token = match.group(0)
        return on_literal(match) if token.startswith('"') else token
    return TOKEN.sub(one, source)


def missing():
    found = []
    for f in files():
        def check(m):
            body = m.group(0)[1:-1]
            bilingual = body == 'Tiếng Việt' or 'Language' in body  # cố ý để nguyên ở mọi ngôn ngữ
            if any(ord(c) > 127 and c.isalpha() for c in body) and body not in PAIRS and not bilingual:
                found.append('%s: %s' % (f, body))
            return m.group(0)
        visit(open(f, encoding='utf-8-sig').read(), check)
    return found


def wrap():
    for f in files():
        source = open(f, 'rb').read().decode('utf-8-sig').replace('\r\n', '\n')
        call = 'L.T(' if f.endswith('.cs') else 'Lang.t('

        def one(m):
            token = m.group(0)
            start = source.rfind('\n', 0, m.start()) + 1
            line = source[start:source.find('\n', m.start())]
            if token[1:-1] not in PAIRS or any(s in line for s in SKIP_LINES) or source[:m.start()].endswith(call):
                return token
            return call + token + ')'
        result = visit(source, one)
        if result != source:
            open(f, 'w', encoding='utf-8', newline='\n').write(result)


def generate():
    rows = sorted(PAIRS.items())
    cs = ''.join('        { "%s", "%s" },\n' % row for row in rows)
    open('windows/L.cs', 'w', encoding='utf-8', newline='\n').write('''// Sinh bởi test/i18n.py, sửa bảng dịch ở đó.
using System;
using System.Collections.Generic;
using System.IO;

static class L
{
    static readonly string Setting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanShare", "language");

    public static readonly bool English = File.Exists(Setting) && File.ReadAllText(Setting).Trim() == "en";

    // Có hiệu lực từ lần mở app sau
    public static void Save(bool english)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Setting));
        File.WriteAllText(Setting, english ? "en" : "vi");
    }

    public static string T(string vietnamese)
    {
        string translated;
        return English && Map.TryGetValue(vietnamese, out translated) ? translated : vietnamese;
    }

    static readonly Dictionary<string, string> Map = new Dictionary<string, string>
    {
''' + cs + '''    };
}
''')
    java = ''.join('        add("%s", "%s");\n' % row for row in rows)
    open(JAVA + 'Lang.java', 'w', encoding='utf-8', newline='\n').write('''package vn.spduy.lanshare;

import java.util.HashMap;
import java.util.Map;

// Sinh bởi test/i18n.py, sửa bảng dịch ở đó.
public final class Lang {
    public static volatile boolean english;
    private static final Map<String, String> MAP = new HashMap<>();

    public static String t(String vietnamese) {
        String translated = english ? MAP.get(vietnamese) : null;
        return translated == null ? vietnamese : translated;
    }

    public static String[] all(String[] items) {
        String[] out = new String[items.length];
        for (int i = 0; i < items.length; i++) out[i] = t(items[i]);
        return out;
    }

    private static void add(String vietnamese, String translated) {
        MAP.put(vietnamese, translated);
    }

    static {
''' + java + '''    }
}
''')


if __name__ == '__main__':
    if '--check' in sys.argv:
        left = missing()
        sys.stdout.buffer.write(('\n'.join(left) or 'OK: moi chuoi tieng Viet deu co ban dich').encode('utf-8'))
        sys.exit(1 if left else 0)
    wrap()
    generate()
