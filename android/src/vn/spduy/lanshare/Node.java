package vn.spduy.lanshare;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.ContentValues;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.database.Cursor;
import android.net.Uri;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Environment;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.webkit.MimeTypeMap;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.text.SimpleDateFormat;
import java.util.*;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Phần chạy mạng, dùng chung cho màn hình và dịch vụ chạy nền: nhận, gửi, tìm máy, PIN.
 * Chỉ có một đối tượng trong cả tiến trình.
 */
final class Node {
    interface Listener {
        /** Có gì đó đổi (tiến độ, lịch sử, PIN, thiết bị); gọi trên luồng giao diện. */
        void changed();

        /** File mới đã lưu vào máy. */
        void received();
    }

    /** Một mục chờ gửi: file (uri) hoặc đoạn văn bản. */
    static final class Outgoing {
        Uri uri;
        String text;
        /** Khoá ghi nhớ "đã gửi" của ảnh/video trong thư viện, hoặc null. */
        String sentKey;
    }

    private static final String CHANNEL_STATUS = "status", CHANNEL_RECEIVED = "received";
    private static Node instance;

    static synchronized Node get(Context context) {
        if (instance == null) instance = new Node(context.getApplicationContext());
        return instance;
    }

    private final Context context;
    final SharedPreferences prefs;
    final Peers book;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService sender = Executors.newSingleThreadExecutor();
    private final List<Proto.Job> jobs = new ArrayList<>();
    private final Runnable tick = this::tick;
    private final NotificationManager notifications;
    private final PowerManager.WakeLock awake;
    private final WifiManager.WifiLock wifi;
    private final WifiManager.MulticastLock multicast;

    final List<String> history = new ArrayList<>();
    String status = "Mẹo: giữ một ảnh rồi kéo để chọn nhiều";
    int percent;
    volatile int pin;
    /** Số mục đã gửi xong, để màn hình biết mà cập nhật. */
    int sentCount;
    private volatile ServerSocket server;
    private volatile DatagramSocket discovery;
    private volatile long lastReceive;
    private Listener listener;
    /** Dịch vụ nền đăng ký để cập nhật thông báo thường trực. */
    Runnable serviceUpdate;
    private boolean running;
    private int notificationId = 100;

    private Node(Context context) {
        this.context = context;
        prefs = context.getSharedPreferences("MainActivity", Context.MODE_PRIVATE);
        try {
            book = new Peers(new File(context.getFilesDir(), "peers.txt"), Build.MODEL);
        } catch (IOException e) {
            throw new IllegalStateException(e);
        }
        book.onChanged(this::notifyChanged);
        prefs.edit().remove("peerPin").apply();
        pin = prefs.getInt("pin", 0);
        WifiManager manager = context.getSystemService(WifiManager.class);
        multicast = manager.createMulticastLock("lanshare");
        multicast.setReferenceCounted(false);
        wifi = manager.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "lanshare");
        wifi.setReferenceCounted(false);
        awake = context.getSystemService(PowerManager.class).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "lanshare:copy");
        awake.setReferenceCounted(false);
        notifications = context.getSystemService(NotificationManager.class);
        notifications.createNotificationChannel(
                new NotificationChannel(CHANNEL_STATUS, "Trạng thái", NotificationManager.IMPORTANCE_LOW));
        notifications.createNotificationChannel(
                new NotificationChannel(CHANNEL_RECEIVED, "Đã nhận", NotificationManager.IMPORTANCE_DEFAULT));
    }

    void setListener(Listener value) {
        listener = value;
    }

    /** Màn hình app có đang mở không. */
    boolean visible() {
        return listener != null;
    }

    boolean background() {
        return prefs.getBoolean("background", true);
    }

    // ----- Bật tắt -----

    synchronized void start() {
        if (running) return;
        running = true;
        if (pin == 0 || due()) newPin();
        // Không có khoá này nhiều máy Android bỏ qua gói broadcast, laptop sẽ không tìm thấy
        multicast.acquire();
        try {
            server = new ServerSocket(Proto.TCP_PORT);
            ServerSocket socket = server;
            new Thread(() -> listen(socket)).start();
        } catch (IOException e) {
            say("Không nhận file được: " + e.getMessage());
        }
        try {
            discovery = new DatagramSocket(Proto.UDP_PORT);
            DatagramSocket socket = discovery;
            new Thread(() -> answerDiscovery(socket)).start();
        } catch (IOException e) {
            say("Máy khác sẽ không tự tìm thấy máy này: " + e.getMessage());
        }
        main.post(tick);
    }

    synchronized void stop() {
        if (!running) return;
        running = false;
        try {
            if (server != null) server.close();
        } catch (IOException ignored) {
        }
        if (discovery != null) discovery.close();
        multicast.release();
        main.removeCallbacks(tick);
    }

    // ----- PIN -----

    boolean due() {
        int minutes = prefs.getInt("interval", 0);
        return minutes > 0 && System.currentTimeMillis() - prefs.getLong("pinSetAt", 0) >= minutes * 60000L;
    }

    void newPin() {
        pin = 100000 + new SecureRandom().nextInt(900000);
        prefs.edit().putInt("pin", pin).putLong("pinSetAt", System.currentTimeMillis()).apply();
        Proto.resetFails();
        notifyChanged();
    }

    boolean busy() {
        synchronized (jobs) {
            return !jobs.isEmpty();
        }
    }

    /** Đến hạn thì đổi PIN, nhưng không đổi giữa chừng một loạt file đang nhận. */
    void tick() {
        main.removeCallbacks(tick);
        if (due() && !busy() && System.currentTimeMillis() - lastReceive > 60000) {
            newPin();
            say("PIN đã tự đổi");
        }
        main.postDelayed(tick, 15000);
    }

    // ----- Trạng thái và thông báo -----

    void notifyChanged() {
        main.post(() -> {
            if (listener != null) listener.changed();
            if (serviceUpdate != null) serviceUpdate.run();
        });
    }

    void say(String text) {
        main.post(() -> {
            history.add(0, new SimpleDateFormat("HH:mm  ", Locale.US).format(new Date()) + text);
            status = text;
            notifyChanged();
        });
    }

    Notification statusNotification(PendingIntent stop) {
        Notification.Builder builder = new Notification.Builder(context, CHANNEL_STATUS)
                .setSmallIcon(R.drawable.ic_stat)
                .setContentTitle(busy() ? status : "Sẵn sàng nhận file")
                .setContentText("PIN " + pin)
                .setContentIntent(openApp())
                .setOnlyAlertOnce(true)
                .setOngoing(true);
        if (busy()) builder.setProgress(100, percent, false);
        builder.addAction(new Notification.Action.Builder(null, "Tắt nhận nền", stop).build());
        return builder.build();
    }

    private PendingIntent openApp() {
        return PendingIntent.getActivity(context, 0, new Intent(context, MainActivity.class),
                PendingIntent.FLAG_IMMUTABLE);
    }

    private void popup(String title, String text) {
        Notification note = new Notification.Builder(context, CHANNEL_RECEIVED)
                .setSmallIcon(R.drawable.ic_stat)
                .setContentTitle(title)
                .setContentText(text)
                .setContentIntent(openApp())
                .setAutoCancel(true)
                .build();
        notifications.notify(notificationId++, note);
    }

    // ----- Theo dõi tiến độ, huỷ -----

    private Proto.Job track(Proto.Job job, String verb) {
        long start = System.currentTimeMillis();
        long[] shown = {0};
        job.progress = () -> {
            long now = System.currentTimeMillis();
            if (now - shown[0] < 400 && job.done < job.total) return;
            shown[0] = now;
            long done = job.done, total = Math.max(job.total, 1);
            double speed = done / Math.max((now - start) / 1000.0, 0.001);
            long left = (long) Math.ceil((total - done) / Math.max(speed, 1));
            int value = (int) Math.min(100, done * 100 / total);
            String text = String.format(Locale.US, "%s %d%% · %s/s · còn %d:%02d", verb, value,
                    android.text.format.Formatter.formatShortFileSize(context, (long) speed), left / 60, left % 60);
            main.post(() -> {
                percent = value;
                status = text;
                notifyChanged();
            });
        };
        synchronized (jobs) {
            jobs.add(job);
            awake.acquire(60 * 60 * 1000L);
            wifi.acquire();
        }
        main.post(() -> {
            percent = 0;
            status = verb + "...";
            notifyChanged();
        });
        return job;
    }

    private void untrack(Proto.Job job) {
        synchronized (jobs) {
            jobs.remove(job);
            if (jobs.isEmpty()) {
                if (awake.isHeld()) awake.release();
                if (wifi.isHeld()) wifi.release();
            }
        }
        notifyChanged();
    }

    void cancel() {
        synchronized (jobs) {
            for (Proto.Job job : jobs) job.cancel();
        }
    }

    // ----- Gửi -----

    private String nameOf(Uri uri, long[] size) {
        String name = "file";
        size[0] = -1;
        try (Cursor c = context.getContentResolver().query(uri, null, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                int n = c.getColumnIndex(OpenableColumns.DISPLAY_NAME);
                int s = c.getColumnIndex(OpenableColumns.SIZE);
                if (n >= 0 && c.getString(n) != null) name = c.getString(n);
                if (s >= 0 && !c.isNull(s)) size[0] = c.getLong(s);
            }
        }
        return name;
    }

    /** Gửi lần lượt; onSuccess chạy trên luồng giao diện nếu gửi hết. */
    void send(String target, int code, List<Outgoing> items, Runnable onSuccess) {
        Proto.Job job = new Proto.Job();
        // Đăng ký ngay để nút Huỷ dùng được cả khi còn chờ đợt trước
        track(job, "Gửi");
        sender.execute(() -> {
            int done = 0;
            try {
                long[] size = new long[1];
                for (Outgoing item : items) {
                    if (item.text != null) job.total += item.text.getBytes(StandardCharsets.UTF_8).length;
                    else {
                        nameOf(item.uri, size);
                        job.total += Math.max(size[0], 0);
                    }
                }
                for (Outgoing item : items) {
                    String id;
                    if (item.text != null) {
                        byte[] bytes = item.text.getBytes(StandardCharsets.UTF_8);
                        id = Proto.send(target, Proto.TCP_PORT, code, 1, "", new ByteArrayInputStream(bytes),
                                bytes.length, book, job);
                    } else {
                        String name = nameOf(item.uri, size);
                        if (size[0] < 0) throw new IOException("Không đọc được kích thước " + name);
                        try (InputStream in = context.getContentResolver().openInputStream(item.uri)) {
                            id = Proto.send(target, Proto.TCP_PORT, code, 0, name, in, size[0], book, job);
                        }
                    }
                    if (item.sentKey != null) markSent(id, item.sentKey);
                    done++;
                }
                say(items.get(0).text != null ? "Đã gửi văn bản" : "Đã gửi " + done + " file");
                main.post(() -> {
                    sentCount++;
                    onSuccess.run();
                    notifyChanged();
                });
            } catch (Exception e) {
                say(job.cancelled ? "Đã huỷ sau " + done + "/" + items.size() + " mục" : "Lỗi: " + e.getMessage());
            } finally {
                untrack(job);
            }
        });
    }

    Set<String> sentTo(String peerId) {
        return prefs.getStringSet("sent:" + peerId, Collections.emptySet());
    }

    private void markSent(String peerId, String key) {
        Set<String> keys = new HashSet<>(sentTo(peerId));
        keys.add(key);
        prefs.edit().putStringSet("sent:" + peerId, keys).apply();
    }

    // ----- Nhận -----

    /** Lưu vào Download/LanShare qua MediaStore, không cần xin quyền bộ nhớ. */
    private class Downloads implements Proto.Sink {
        private Uri uri;

        public OutputStream open(String path) throws IOException {
            int slash = path.lastIndexOf('/');
            String name = path.substring(slash + 1);
            String folder = Environment.DIRECTORY_DOWNLOADS + "/LanShare";
            if (slash > 0) folder += "/" + path.substring(0, slash);
            ContentValues values = new ContentValues();
            values.put(MediaStore.MediaColumns.DISPLAY_NAME, name);
            values.put(MediaStore.MediaColumns.RELATIVE_PATH, folder);
            values.put(MediaStore.MediaColumns.IS_PENDING, 1);
            String type = MimeTypeMap.getSingleton()
                    .getMimeTypeFromExtension(name.substring(name.lastIndexOf('.') + 1).toLowerCase(Locale.US));
            if (type != null) values.put(MediaStore.MediaColumns.MIME_TYPE, type);
            uri = context.getContentResolver().insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values);
            if (uri == null) throw new IOException("Không tạo được file");
            return context.getContentResolver().openOutputStream(uri);
        }

        public void close(boolean ok) {
            if (!ok) {
                context.getContentResolver().delete(uri, null, null);
                return;
            }
            ContentValues values = new ContentValues();
            values.put(MediaStore.MediaColumns.IS_PENDING, 0);
            context.getContentResolver().update(uri, values, null, null);
        }
    }

    private void listen(ServerSocket socket) {
        while (!socket.isClosed()) {
            Socket client;
            try {
                client = socket.accept();
            } catch (IOException e) {
                break;
            }
            new Thread(() -> {
                Proto.Job job = track(new Proto.Job(), "Nhận");
                try {
                    Proto.Received got = Proto.receive(client, pin, new Downloads(), book, job);
                    if (got.text != null) deliverText(got);
                    else {
                        say("Đã nhận " + got.path);
                        popup("Đã nhận từ " + got.sender, got.path);
                        main.post(() -> {
                            if (listener != null) listener.received();
                        });
                    }
                } catch (Exception e) {
                    say(job.cancelled ? "Đã huỷ nhận" : "Lỗi: " + e.getMessage());
                } finally {
                    lastReceive = System.currentTimeMillis();
                    untrack(job);
                }
            }).start();
        }
    }

    private void deliverText(Proto.Received got) {
        main.post(() -> {
            context.getSystemService(ClipboardManager.class)
                    .setPrimaryClip(ClipData.newPlainText("LanShare", got.text));
            say("Văn bản từ " + got.sender + " đã vào clipboard: " + got.text);
            popup("Văn bản từ " + got.sender + " (đã chép)", got.text);
        });
    }

    // ----- Tìm máy -----

    static List<InterfaceAddress> localAddresses() {
        List<InterfaceAddress> result = new ArrayList<>();
        try {
            for (NetworkInterface n : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                // Bỏ qua mạng di động
                if (!n.isUp() || n.isLoopback() || n.getName().startsWith("rmnet")) continue;
                for (InterfaceAddress a : n.getInterfaceAddresses())
                    if (a.getAddress() instanceof Inet4Address) result.add(a);
            }
        } catch (SocketException ignored) {
        }
        return result;
    }

    private static String text(DatagramPacket p) {
        return new String(p.getData(), 0, p.getLength(), StandardCharsets.UTF_8);
    }

    private void answerDiscovery(DatagramSocket socket) {
        byte[] reply = ("LANSHARE!" + book.myId + Build.MODEL).getBytes(StandardCharsets.UTF_8);
        while (!socket.isClosed()) {
            try {
                DatagramPacket packet = new DatagramPacket(new byte[64], 64);
                socket.receive(packet);
                if (!"LANSHARE?".equals(text(packet))) continue;
                socket.send(new DatagramPacket(reply, reply.length, packet.getSocketAddress()));
            } catch (IOException ignored) {
            }
        }
    }

    interface Found {
        void at(String ip);
    }

    void discover(Found result) {
        say("Đang tìm...");
        new Thread(() -> {
            Map<String, String> found = new LinkedHashMap<>();
            String preferred = null;
            byte[] question = "LANSHARE?".getBytes(StandardCharsets.UTF_8);
            for (InterfaceAddress local : localAddresses()) {
                if (local.getBroadcast() == null) continue;
                try (DatagramSocket socket = new DatagramSocket(0, local.getAddress())) {
                    socket.setBroadcast(true);
                    socket.setSoTimeout(1500);
                    socket.send(new DatagramPacket(question, question.length, local.getBroadcast(), Proto.UDP_PORT));
                    // Có router không chuyển broadcast giữa LAN và Wi-Fi: hỏi thêm từng địa chỉ trong dải /24
                    byte[] ip = local.getAddress().getAddress();
                    for (int i = 1; i < 255; i++) {
                        ip[3] = (byte) i;
                        try {
                            socket.send(new DatagramPacket(question, question.length, InetAddress.getByAddress(ip),
                                    Proto.UDP_PORT));
                        } catch (IOException ignored) {
                        }
                    }
                    while (true) {
                        DatagramPacket packet = new DatagramPacket(new byte[256], 256);
                        socket.receive(packet);
                        String answer = text(packet);
                        if (answer.startsWith("LANSHARE!") && answer.length() >= 41
                                && !packet.getAddress().equals(local.getAddress())) {
                            String address = packet.getAddress().getHostAddress();
                            String id = answer.substring(9, 41);
                            found.put(address, answer.substring(41));
                            book.seen(id, answer.substring(41), address); // máy đã lưu đổi IP thì cập nhật
                            if (book.key(id) != null) preferred = address;
                        }
                    }
                } catch (IOException ignored) { // hết thời gian chờ
                }
            }
            for (Map.Entry<String, String> device : found.entrySet())
                say("Thấy " + device.getValue() + " (" + device.getKey() + ")");
            if (found.isEmpty()) say("Không thấy máy nào. Hãy mở app bên kia, hoặc nhập IP bằng tay.");
            else {
                String choice = preferred != null ? preferred : found.keySet().iterator().next();
                main.post(() -> result.at(choice));
            }
        }).start();
    }
}
