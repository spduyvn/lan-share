package vn.spduy.lanshare;

import android.app.DownloadManager;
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
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.graphics.Bitmap;
import android.database.Cursor;
import android.net.Uri;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Environment;
import android.os.Handler;
import android.os.Looper;
import android.os.ParcelFileDescriptor;
import android.os.PowerManager;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.util.Size;
import android.webkit.MimeTypeMap;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.text.SimpleDateFormat;
import java.util.*;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.function.Consumer;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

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

        /** Hỏi người dùng có/không. */
        void ask(String question, String yes, Consumer<Boolean> answer);
    }

    /** Một mục chờ gửi: file (uri) hoặc đoạn văn bản. */
    static final class Outgoing {
        Uri uri;
        String text;
        /** Khoá ghi nhớ "đã gửi" của ảnh/video trong thư viện, hoặc null. */
        String sentKey;
    }

    private static final String CHANNEL_STATUS = "status", CHANNEL_RECEIVED = "received";
    private static final int BROWSE_LIMIT = 1000;
    private static Node instance;
    /** Chờ bao lâu không có file mới thì coi như đợt gửi đã dừng. */
    private static final long BATCH_WAIT = 15000;
    private final Map<String, BatchNotice> batches = new HashMap<>();
    /** Đường link http/https, không lấy dấu câu dính ở cuối. */
    private static final Pattern LINK =
            Pattern.compile("https?://[^\\s<>\"]*[^\\s<>\".,;:!?)\\]}']", Pattern.CASE_INSENSITIVE);

    /** Câu hỏi "nhận hay không" đang chờ trả lời từ thông báo. */
    private final Map<Integer, Consumer<Boolean>> questions = new HashMap<>();
    private final Map<String, Boolean> approved = new HashMap<>();
    private final Object asking = new Object();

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
    String status = "";
    int percent;
    volatile int pin;
    /** Số mục đã gửi xong, để màn hình biết mà cập nhật. */
    int sentCount;
    /** Máy vừa ghép đôi, để màn hình chọn sẵn. */
    String pairedHost;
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
        Lang.english = prefs.getBoolean("english", false);
        try {
            book = new Peers(new File(context.getFilesDir(), "peers.txt"), Build.MODEL);
        } catch (IOException e) {
            throw new IllegalStateException(e);
        }
        status = Lang.t("Mẹo: giữ một ảnh rồi kéo để chọn nhiều");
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
                new NotificationChannel(CHANNEL_STATUS, Lang.t("Trạng thái"), NotificationManager.IMPORTANCE_LOW));
        notifications.createNotificationChannel(
                new NotificationChannel(CHANNEL_RECEIVED, Lang.t("Đã nhận"), NotificationManager.IMPORTANCE_DEFAULT));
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
            say(Lang.t("Không nhận file được: ") + e.getMessage());
        }
        try {
            discovery = new DatagramSocket(Proto.UDP_PORT);
            DatagramSocket socket = discovery;
            new Thread(() -> answerDiscovery(socket)).start();
        } catch (IOException e) {
            say(Lang.t("Máy khác sẽ không tự tìm thấy máy này: ") + e.getMessage());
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
            say(Lang.t("PIN đã tự đổi"));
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
                .setContentTitle(busy() ? status : Lang.t("Sẵn sàng nhận file"))
                .setContentText("PIN " + pin)
                .setContentIntent(openApp())
                .setOnlyAlertOnce(true)
                .setOngoing(true);
        if (busy()) builder.setProgress(100, percent, false);
        builder.addAction(new Notification.Action.Builder(null, Lang.t("Tắt nhận nền"), stop).build());
        return builder.build();
    }

    private PendingIntent openApp() {
        return PendingIntent.getActivity(context, 0, new Intent(context, MainActivity.class),
                PendingIntent.FLAG_IMMUTABLE);
    }

    private void popup(String title, String text) {
        notifications.notify(notificationId++, note(title, text).build());
    }

    private Notification.Builder note(String title, String text) {
        return new Notification.Builder(context, CHANNEL_RECEIVED)
                .setSmallIcon(R.drawable.ic_stat)
                .setContentTitle(title)
                .setContentText(text)
                .setContentIntent(openApp())
                .setAutoCancel(true);
    }

    private PendingIntent view(Intent intent) {
        return PendingIntent.getActivity(context, notificationId, intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
    }

    /** Thông báo đã nhận file: chạm là mở file. */
    private void popupFile(String title, String text, Uri file) {
        String type = context.getContentResolver().getType(file);
        Intent open = new Intent(Intent.ACTION_VIEW)
                .setDataAndType(file, type == null ? "*/*" : type)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        Notification note = note(title, text + "\n" + Lang.t("Chạm để mở")).setContentIntent(view(open)).build();
        notifications.notify(notificationId++, note);
    }

    /** Một đợt gửi nhiều file chỉ báo một lần. */
    private final class BatchNotice implements Runnable {
        final int id = notificationId++;
        final int count;
        final String sender;
        int done;

        BatchNotice(Proto.Received got) {
            count = got.count;
            sender = got.sender;
        }

        /** Chạy khi đủ file, hoặc khi đợt gửi dừng giữa chừng. */
        public void run() {
            if (done < count && busy()) {
                main.postDelayed(this, BATCH_WAIT);
                return;
            }
            String files = (done < count ? done + "/" + count : String.valueOf(count)) + Lang.t(" file");
            Intent open = new Intent(DownloadManager.ACTION_VIEW_DOWNLOADS);
            notifications.notify(id, note(Lang.t("Đã nhận từ ") + sender, files + "\n" + Lang.t("Chạm để mở"))
                    .setContentIntent(view(open))
                    .setOnlyAlertOnce(true)
                    .build());
        }
    }

    /** Đếm một mục của đợt gửi; chỉ gọi trên luồng giao diện. */
    private void countInBatch(Proto.Received got) {
        BatchNotice batch = batches.get(got.batchId);
        if (batch == null) batches.put(got.batchId, batch = new BatchNotice(got));
        main.removeCallbacks(batch);
        batch.done = Math.min(batch.done + 1, batch.count);
        if (batch.done == batch.count) batch.run();
        else main.postDelayed(batch, BATCH_WAIT);
    }

    /** Văn bản có đường link thì thêm nút mở bằng trình duyệt. */
    private void popupText(String title, String text) {
        Notification.Builder note = note(title, text).setStyle(new Notification.BigTextStyle().bigText(text));
        Matcher link = LINK.matcher(text);
        if (link.find()) {
            Intent open = new Intent(Intent.ACTION_VIEW, Uri.parse(link.group()).normalizeScheme());
            note.addAction(new Notification.Action.Builder(null, Lang.t("Mở liên kết"), view(open)).build());
        }
        notifications.notify(notificationId++, note.build());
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
            double speed = job.moved / Math.max((now - start) / 1000.0, 0.001);
            long left = (long) Math.ceil((total - done) / Math.max(speed, 1));
            int value = (int) Math.min(100, done * 100 / total);
            String text = String.format(Locale.US, Lang.t("%s %d%% · %s/s · còn %d:%02d"), verb, value,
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
        send(target, code, items, onSuccess, null);
    }

    /** onEnd nhận câu kết quả cuối cùng, dù gửi được hay không. */
    void send(String target, int code, List<Outgoing> items, Runnable onSuccess, Consumer<String> onEnd) {
        Proto.Job job = new Proto.Job();
        // Đăng ký ngay để nút Huỷ dùng được cả khi còn chờ đợt trước
        track(job, Lang.t("Gửi"));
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
                Proto.Batch batch = new Proto.Batch();
                batch.count = items.size();
                batch.total = job.total;
                for (Outgoing item : items) {
                    String id = sendOne(target, code, item, batch, job);
                    if (item.sentKey != null) markSent(id, item.sentKey);
                    done++;
                }
                say(items.get(0).text != null ? Lang.t("Đã gửi văn bản") : Lang.t("Đã gửi ") + done + Lang.t(" file"));
                main.post(() -> {
                    sentCount++;
                    onSuccess.run();
                    notifyChanged();
                });
            } catch (Exception e) {
                say(job.cancelled ? Lang.t("Đã huỷ sau ") + done + "/" + items.size() + Lang.t(" mục") : Lang.t("Lỗi: ") + e.getMessage());
            } finally {
                untrack(job);
                // Xếp sau lời gọi say() ở trên nên status đã là câu kết quả
                if (onEnd != null) main.post(() -> onEnd.accept(status));
            }
        });
    }

    private long modifiedOf(Uri uri) {
        // Tên cột khác nhau giữa thư viện ảnh và trình chọn file
        try (Cursor c = context.getContentResolver().query(uri, null, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                for (String column : new String[]{"last_modified", MediaStore.MediaColumns.DATE_MODIFIED}) {
                    int i = c.getColumnIndex(column);
                    if (i >= 0 && !c.isNull(i)) return c.getLong(i);
                }
            }
        }
        return 0;
    }

    /** Đứt mạng giữa chừng thì tự thử lại, máy nhận cho biết đã có bao nhiêu để gửi tiếp. */
    private String sendOne(String target, int code, Outgoing item, Proto.Batch batch, Proto.Job job) throws IOException {
        long[] size = new long[1];
        byte[] text = item.text == null ? null : item.text.getBytes(StandardCharsets.UTF_8);
        String name = "";
        byte[] key = null;
        if (text == null) {
            name = nameOf(item.uri, size);
            if (size[0] < 0) throw new IOException(Lang.t("Không đọc được kích thước ") + name);
            key = Proto.transferKey(name, size[0], modifiedOf(item.uri));
        } else size[0] = text.length;
        long before = job.done;
        for (int attempt = 1; ; attempt++) {
            job.done = before;
            try (InputStream in = text != null ? new ByteArrayInputStream(text)
                    : context.getContentResolver().openInputStream(item.uri)) {
                return Proto.send(target, Proto.TCP_PORT, code, text != null ? Proto.TEXT : Proto.FILE, name, in,
                        size[0], key, batch, book, job);
            } catch (Proto.Rejected e) {
                throw e;
            } catch (IOException e) {
                if (job.cancelled || attempt == 4) throw e;
            }
            say(Lang.t("Mất kết nối, thử lại lần ") + attempt + "...");
            for (int i = 0; i < attempt * 20 && !job.cancelled; i++) {
                try {
                    Thread.sleep(100);
                } catch (InterruptedException e) {
                    throw new IOException(e);
                }
            }
            if (job.cancelled) throw new IOException(Lang.t("Đã huỷ"));
        }
    }

    /** Ghép đôi từ mã QR: chỉ bắt tay, không gửi file. */
    void pair(String target, int code) {
        Proto.Job job = track(new Proto.Job(), Lang.t("Ghép đôi"));
        sender.execute(() -> {
            try {
                Proto.send(target, Proto.TCP_PORT, code, Proto.PAIR, "", null, 0, null, new Proto.Batch(), book, job);
                say(Lang.t("Đã ghép đôi với máy ") + target);
                main.post(() -> {
                    prefs.edit().putString("host", target).apply();
                    pairedHost = target;
                    notifyChanged();
                });
            } catch (Exception e) {
                say(Lang.t("Không ghép đôi được: ") + e.getMessage());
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

    /** Lưu vào Download/LanShare qua MediaStore, không cần xin quyền bộ nhớ. File dở dang được nhớ để ghi tiếp. */
    private class Downloads implements Proto.Sink {
        Uri uri;
        private String remember;

        public long partial(String key) {
            String saved = prefs.getString("part:" + key, null);
            if (saved == null) return 0;
            try (ParcelFileDescriptor file = context.getContentResolver().openFileDescriptor(Uri.parse(saved), "r")) {
                return Math.max(file.getStatSize(), 0);
            } catch (Exception gone) { // Android tự xoá file dở dang sau vài ngày
                prefs.edit().remove("part:" + key).apply();
                return 0;
            }
        }

        public OutputStream open(String path, String key, long offset) throws IOException {
            remember = "part:" + key;
            String saved = prefs.getString(remember, null);
            if (saved != null) {
                uri = Uri.parse(saved);
                if (offset > 0) return context.getContentResolver().openOutputStream(uri, "wa");
                context.getContentResolver().delete(uri, null, null);
            }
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
            if (uri == null) throw new IOException(Lang.t("Không tạo được file"));
            prefs.edit().putString(remember, uri.toString()).apply();
            return context.getContentResolver().openOutputStream(uri);
        }

        public void close(boolean ok, boolean discard) {
            // Đứt mạng thì giữ nguyên để lần sau ghi tiếp
            if (!ok && !discard) return;
            prefs.edit().remove(remember).apply();
            if (!ok) {
                context.getContentResolver().delete(uri, null, null);
                return;
            }
            ContentValues values = new ContentValues();
            values.put(MediaStore.MediaColumns.IS_PENDING, 0);
            context.getContentResolver().update(uri, values, null, null);
        }
    }

    /** Thư viện ảnh cho laptop đã ghép đôi duyệt. */
    private class Media implements Proto.Library {
        private final Map<String, Gallery.Item> items = new HashMap<>();

        public byte[] list() throws IOException {
            StringBuilder lines = new StringBuilder();
            int count = 0;
            for (Gallery.Item item : Gallery.query(context)) {
                String id = (item.video ? "v" : "i") + item.id;
                items.put(id, item);
                String name = item.name == null ? id : item.name.replace('\t', ' ').replace('\n', ' ');
                lines.append(id).append('\t').append(item.video ? 1 : 0).append('\t').append(item.size)
                        .append('\t').append(item.date).append('\t').append(name).append('\n');
                if (++count == BROWSE_LIMIT) break;
            }
            return lines.toString().getBytes(StandardCharsets.UTF_8);
        }

        /** Chỉ cho lấy đúng ảnh, video trong thư viện. */
        private Gallery.Item find(String id) throws IOException {
            if (items.isEmpty()) list();
            Gallery.Item item = items.get(id);
            if (item == null) throw new IOException(Lang.t("Không còn file này"));
            return item;
        }

        public byte[] thumbnail(String id) throws IOException {
            Bitmap bitmap = context.getContentResolver().loadThumbnail(find(id).uri(), new Size(240, 240), null);
            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            bitmap.compress(Bitmap.CompressFormat.JPEG, 75, bytes);
            return bytes.toByteArray();
        }

        public Proto.Source open(String id) throws IOException {
            Gallery.Item item = find(id);
            long[] size = new long[1];
            String name = nameOf(item.uri(), size);
            if (size[0] < 0) throw new IOException(Lang.t("Không đọc được ") + name);
            return new Proto.Source(name, size[0], context.getContentResolver().openInputStream(item.uri()));
        }
    }

    private class Decide implements Proto.Gate {
        public boolean approve(Proto.Received info) {
            if (!prefs.getBoolean("ask", false)) return true;
            synchronized (asking) {
                Boolean known = approved.get(info.batchId);
                if (known != null) return known;
                String what = info.kind == Proto.TEXT ? Lang.t("một đoạn văn bản")
                        : info.count > 1 ? info.count + " file (" + readable(info.total) + ")"
                        : info.name + " (" + readable(info.size) + ")";
                boolean answer = askUser(info.sender + Lang.t(" muốn gửi ") + what);
                approved.put(info.batchId, answer);
                return answer;
            }
        }

        public Proto.Library library() {
            if (!prefs.getBoolean("browse", false)) return null;
            say(Lang.t("Máy đã ghép đôi đang xem thư viện ảnh"));
            return new Media();
        }
    }

    private String readable(long bytes) {
        return android.text.format.Formatter.formatShortFileSize(context, bytes);
    }

    /** Chờ người dùng trả lời tối đa 60 giây, qua hộp thoại nếu app đang mở, không thì qua thông báo. */
    private boolean askUser(String question) {
        CountDownLatch done = new CountDownLatch(1);
        boolean[] result = {false};
        Consumer<Boolean> answer = yes -> {
            result[0] = yes;
            done.countDown();
        };
        int id = notificationId++;
        main.post(() -> {
            if (listener != null) {
                listener.ask(question + ".", Lang.t("Nhận"), answer);
                return;
            }
            questions.put(id, answer);
            Notification note = new Notification.Builder(context, CHANNEL_RECEIVED)
                    .setSmallIcon(R.drawable.ic_stat)
                    .setContentTitle(Lang.t("Nhận file?"))
                    .setContentText(question)
                    .setStyle(new Notification.BigTextStyle().bigText(question))
                    .addAction(reply(id, true, Lang.t("Nhận")))
                    .addAction(reply(id, false, Lang.t("Từ chối")))
                    .build();
            notifications.notify(id, note);
        });
        try {
            done.await(60, TimeUnit.SECONDS);
        } catch (InterruptedException ignored) {
        }
        main.post(() -> {
            questions.remove(id);
            notifications.cancel(id);
        });
        return result[0];
    }

    private Notification.Action reply(int id, boolean yes, String label) {
        Intent intent = new Intent(context, ReceiveService.class).setAction(yes ? "yes" : "no").putExtra("id", id);
        PendingIntent pending = PendingIntent.getService(context, id * 2 + (yes ? 1 : 0), intent,
                PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
        return new Notification.Action.Builder(null, label, pending).build();
    }

    void answered(int id, boolean yes) {
        Consumer<Boolean> answer = questions.remove(id);
        if (answer != null) answer.accept(yes);
        notifications.cancel(id);
    }

    /** File APK nhận được có phải bản LanShare mới hơn không; nếu phải thì mời cài. */
    private void offerUpdate(Uri apk) {
        File copy = new File(context.getCacheDir(), "update.apk");
        try (InputStream in = context.getContentResolver().openInputStream(apk);
             OutputStream out = new FileOutputStream(copy)) {
            byte[] buffer = new byte[65536];
            for (int n; (n = in.read(buffer)) > 0; ) out.write(buffer, 0, n);
        } catch (IOException e) {
            return;
        }
        PackageManager packages = context.getPackageManager();
        PackageInfo info = packages.getPackageArchiveInfo(copy.getPath(), 0);
        long mine;
        try {
            mine = packages.getPackageInfo(context.getPackageName(), 0).getLongVersionCode();
        } catch (PackageManager.NameNotFoundException e) {
            return;
        }
        copy.delete();
        // Chữ ký do Android tự kiểm khi cài đè: khác khoá ký thì không cài được
        if (info == null || !context.getPackageName().equals(info.packageName) || info.getLongVersionCode() <= mine) return;
        Intent install = new Intent(Intent.ACTION_VIEW)
                .setDataAndType(apk, "application/vnd.android.package-archive")
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
        main.post(() -> {
            String title = Lang.t("Có bản LanShare ") + info.versionName;
            if (listener != null) {
                listener.ask(title + Lang.t(". Cài ngay?"), Lang.t("Cài"), yes -> {
                    if (yes) context.startActivity(install);
                });
                return;
            }
            notifications.notify(notificationId++, new Notification.Builder(context, CHANNEL_RECEIVED)
                    .setSmallIcon(R.drawable.ic_stat)
                    .setContentTitle(title)
                    .setContentText(Lang.t("Chạm để cài"))
                    .setContentIntent(PendingIntent.getActivity(context, 2, install,
                            PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT))
                    .setAutoCancel(true)
                    .build());
        });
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
                Proto.Job job = track(new Proto.Job(), Lang.t("Nhận"));
                try {
                    Downloads downloads = new Downloads();
                    Proto.Received got = Proto.receive(client, pin, downloads, book, job, new Decide());
                    if (got.kind == Proto.PAIR) {
                        say(Lang.t("Đã ghép đôi với ") + got.sender);
                        popup(Lang.t("Đã ghép đôi"), got.sender);
                    } else if (got.kind == Proto.BROWSE) say(got.sender + Lang.t(" đã xem thư viện ảnh"));
                    else if (got.text != null) deliverText(got);
                    else {
                        say(Lang.t("Đã nhận ") + got.path);
                        if (got.count <= 1) popupFile(Lang.t("Đã nhận từ ") + got.sender, got.path, downloads.uri);
                        main.post(() -> {
                            if (got.count > 1) countInBatch(got);
                            if (listener != null) listener.received();
                        });
                        if (got.path.equals("LanShare.apk")) offerUpdate(downloads.uri);
                    }
                } catch (Exception e) {
                    say(job.cancelled ? Lang.t("Đã huỷ nhận") : Lang.t("Lỗi: ") + e.getMessage());
                } finally {
                    lastReceive = System.currentTimeMillis();
                    untrack(job);
                }
            }).start();
        }
    }

    private void deliverText(Proto.Received got) {
        main.post(() -> {
            if (got.count > 1) countInBatch(got); // đoạn chữ gửi kèm file cũng tính vào đợt
            context.getSystemService(ClipboardManager.class)
                    .setPrimaryClip(ClipData.newPlainText("LanShare", got.text));
            say(Lang.t("Văn bản từ ") + got.sender + Lang.t(" đã vào clipboard: ") + got.text);
            popupText(Lang.t("Văn bản từ ") + got.sender + Lang.t(" (đã chép)"), got.text);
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
        say(Lang.t("Đang tìm..."));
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
                say(Lang.t("Thấy ") + device.getValue() + " (" + device.getKey() + ")");
            if (found.isEmpty()) say(Lang.t("Không thấy máy nào. Hãy mở app bên kia, hoặc nhập IP bằng tay."));
            else {
                String choice = preferred != null ? preferred : found.keySet().iterator().next();
                main.post(() -> result.at(choice));
            }
        }).start();
    }
}
