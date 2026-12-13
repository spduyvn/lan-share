package vn.spduy.lanshare;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.database.Cursor;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.provider.Settings;
import android.text.InputType;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.view.WindowManager;
import android.widget.*;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.util.*;

public class MainActivity extends Activity {
    /** File nhận từ menu Chia sẻ hoặc nút "File khác", chờ gửi. */
    private final List<Uri> pending = new ArrayList<>();
    private final List<String> history = new ArrayList<>();
    private final TextView[] tabs = new TextView[3];
    private EditText host, peerPin;
    private Button send;
    private ProgressBar bar;
    private TextView info, status, selectAll, emptyText;
    private Button emptyButton;
    private LinearLayout empty;
    private GridView grid;
    private Gallery gallery;
    private boolean sending;
    private int loads;
    private SharedPreferences prefs;
    private ServerSocket server;
    private DatagramSocket discovery;
    private WifiManager.MulticastLock lock;
    private int pin;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        prefs = getPreferences(MODE_PRIVATE);
        pin = prefs.getInt("pin", 0);
        if (pin == 0) {
            pin = 100000 + new SecureRandom().nextInt(900000);
            prefs.edit().putInt("pin", pin).apply();
        }
        buildUi();
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);

        // Không có khoá này nhiều máy Android bỏ qua gói broadcast, laptop sẽ không tìm thấy
        lock = getApplicationContext().getSystemService(WifiManager.class).createMulticastLock("lanshare");
        lock.acquire();
        new Thread(this::listen).start();
        new Thread(this::answerDiscovery).start();
        takeShared(getIntent());
        if (state == null && access() == NONE) requestMedia();
    }

    private static final int NONE = 0, PARTIAL = 1, FULL = 2;

    private int dp(int value) {
        return (int) (value * getResources().getDisplayMetrics().density);
    }

    private GradientDrawable rounded(int color, int radius) {
        GradientDrawable shape = new GradientDrawable();
        shape.setColor(getColor(color));
        shape.setCornerRadius(dp(radius));
        return shape;
    }

    private LinearLayout row() {
        LinearLayout row = new LinearLayout(this);
        row.setGravity(Gravity.CENTER_VERTICAL);
        return row;
    }

    private TextView label(String text, int size, int color) {
        TextView view = new TextView(this);
        view.setText(text);
        view.setTextSize(size);
        view.setTextColor(getColor(color));
        return view;
    }

    private TextView chip(String text, View.OnClickListener click) {
        TextView view = label(text, 14, R.color.text);
        view.setPadding(dp(14), dp(7), dp(14), dp(7));
        view.setOnClickListener(click);
        return view;
    }

    private Button button(String text, boolean filled, View.OnClickListener click) {
        Button button = new Button(this);
        button.setText(text);
        button.setAllCaps(false);
        button.setTextColor(filled ? 0xFFFFFFFF : getColor(R.color.accent));
        button.setBackground(rounded(filled ? R.color.accent : R.color.soft, 12));
        button.setStateListAnimator(null);
        button.setPadding(dp(16), 0, dp(16), 0);
        button.setOnClickListener(click);
        return button;
    }

    private EditText input(String hint, int type, String key) {
        EditText field = new EditText(this);
        field.setHint(hint);
        field.setInputType(type);
        field.setTextSize(16);
        field.setText(prefs.getString(key, ""));
        return field;
    }

    private static LinearLayout.LayoutParams size(int width, int height, float weight) {
        return new LinearLayout.LayoutParams(width, height, weight);
    }

    private void buildUi() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setFitsSystemWindows(true);
        root.setFocusableInTouchMode(true);

        LinearLayout header = row();
        header.setPadding(dp(16), dp(10), dp(8), dp(4));
        TextView title = label("LanShare", 24, R.color.text);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        header.addView(title, size(0, -2, 1));
        header.addView(chip("Lịch sử", v -> showHistory()));
        root.addView(header);
        info = label("", 13, R.color.sub);
        info.setPadding(dp(16), 0, dp(16), dp(8));
        root.addView(info);

        LinearLayout peer = row();
        peer.setBackground(rounded(R.color.card, 16));
        peer.setPadding(dp(8), dp(4), dp(8), dp(4));
        host = input("IP máy nhận", InputType.TYPE_CLASS_PHONE, "host");
        peerPin = input("PIN", InputType.TYPE_CLASS_NUMBER, "peerPin");
        peer.addView(host, size(0, -2, 3));
        peer.addView(peerPin, size(0, -2, 2));
        peer.addView(button("Tìm", false, v -> new Thread(this::discover).start()), size(-2, dp(42), 0));
        LinearLayout.LayoutParams margins = size(-1, -2, 0);
        margins.setMargins(dp(12), 0, dp(12), 0);
        root.addView(peer, margins);

        LinearLayout filters = row();
        filters.setPadding(dp(12), dp(8), dp(12), dp(8));
        String[] names = {"Tất cả", "Ảnh", "Video"};
        for (int i = 0; i < names.length; i++) {
            int filter = i;
            tabs[i] = chip(names[i], v -> showTab(filter));
            filters.addView(tabs[i]);
        }
        filters.addView(new View(this), size(0, 0, 1));
        selectAll = chip("Chọn tất cả", v -> {
            gallery.toggleAll();
            updateSend();
        });
        selectAll.setTextColor(getColor(R.color.accent));
        filters.addView(selectAll);
        root.addView(filters);

        gallery = new Gallery(this);
        FrameLayout content = new FrameLayout(this);
        grid = new GridView(this);
        grid.setNumColumns(GridView.AUTO_FIT);
        grid.setColumnWidth(dp(108));
        grid.setStretchMode(GridView.STRETCH_COLUMN_WIDTH);
        grid.setHorizontalSpacing(dp(2));
        grid.setVerticalSpacing(dp(2));
        grid.setAdapter(gallery);
        grid.setOnItemClickListener((parent, view, position, id) -> {
            gallery.toggle(position);
            updateSend();
        });
        new DragSelect(grid, gallery, this::updateSend);
        content.addView(grid);
        empty = new LinearLayout(this);
        empty.setOrientation(LinearLayout.VERTICAL);
        empty.setGravity(Gravity.CENTER);
        empty.setPadding(dp(32), 0, dp(32), 0);
        emptyText = label("", 15, R.color.sub);
        emptyText.setGravity(Gravity.CENTER);
        emptyText.setPadding(0, 0, 0, dp(12));
        empty.addView(emptyText);
        emptyButton = button("Cho phép truy cập", true, v -> requestMedia());
        empty.addView(emptyButton, size(-2, dp(44), 0));
        content.addView(empty);
        root.addView(content, size(-1, 0, 1));

        LinearLayout bottom = new LinearLayout(this);
        bottom.setOrientation(LinearLayout.VERTICAL);
        bottom.setBackgroundColor(getColor(R.color.card));
        bottom.setPadding(dp(12), dp(6), dp(12), dp(10));
        status = label("Mẹo: giữ một ảnh rồi kéo để chọn nhiều", 13, R.color.sub);
        status.setSingleLine();
        status.setEllipsize(TextUtils.TruncateAt.MIDDLE);
        status.setOnClickListener(v -> showHistory());
        bottom.addView(status);
        bar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        bottom.addView(bar, size(-1, -2, 0));
        LinearLayout actions = row();
        actions.addView(button("File khác", false, v -> {
            Intent pick = new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                    .setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
            startActivityForResult(pick, 1);
        }), size(-2, dp(48), 0));
        send = button("Gửi", true, v -> confirmSend());
        LinearLayout.LayoutParams wide = size(0, dp(48), 1);
        wide.setMarginStart(dp(8));
        actions.addView(send, wide);
        bottom.addView(actions);
        root.addView(bottom);

        setContentView(root);
        showTab(Gallery.ALL);
    }

    private void showTab(int filter) {
        for (int i = 0; i < tabs.length; i++)
            tabs[i].setBackground(i == filter ? rounded(R.color.soft, 18) : null);
        gallery.setFilter(filter);
        updateSend();
    }

    private void updateSend() {
        int count = pending.isEmpty() ? gallery.selection().size() : pending.size();
        send.setText(sending ? "Đang gửi..." : count == 0 ? "Chọn ảnh để gửi" : "Gửi " + count + " file");
        send.setEnabled(!sending && count > 0);
        send.setAlpha(send.isEnabled() ? 1f : 0.5f);
        selectAll.setText(gallery.allSelected() ? "Bỏ chọn" : "Chọn tất cả");
    }

    private void showHistory() {
        new AlertDialog.Builder(this).setTitle("Lịch sử")
                .setMessage(history.isEmpty() ? "Chưa có gì" : String.join("\n\n", history))
                .setPositiveButton("Đóng", null).show();
    }

    private boolean granted(String permission) {
        return checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED;
    }

    private int access() {
        if (Build.VERSION.SDK_INT < 33) return granted(Manifest.permission.READ_EXTERNAL_STORAGE) ? FULL : NONE;
        boolean images = granted(Manifest.permission.READ_MEDIA_IMAGES);
        boolean videos = granted(Manifest.permission.READ_MEDIA_VIDEO);
        if (images && videos) return FULL;
        boolean some = Build.VERSION.SDK_INT >= 34
                && granted(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED);
        return images || videos || some ? PARTIAL : NONE;
    }

    private void requestMedia() {
        String[] wanted = Build.VERSION.SDK_INT >= 34 ? new String[]{Manifest.permission.READ_MEDIA_IMAGES,
                Manifest.permission.READ_MEDIA_VIDEO, Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED}
                : Build.VERSION.SDK_INT >= 33 ? new String[]{Manifest.permission.READ_MEDIA_IMAGES,
                Manifest.permission.READ_MEDIA_VIDEO}
                : new String[]{Manifest.permission.READ_EXTERNAL_STORAGE};
        // Đã bị từ chối hẳn thì Android không hỏi nữa, phải bật trong Cài đặt
        if (prefs.getBoolean("asked", false) && !shouldShowRequestPermissionRationale(wanted[0])) {
            startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                    Uri.fromParts("package", getPackageName(), null)));
            return;
        }
        requestPermissions(wanted, 2);
    }

    @Override
    public void onRequestPermissionsResult(int request, String[] permissions, int[] results) {
        if (results.length > 0) prefs.edit().putBoolean("asked", true).apply();
        loadGallery();
    }

    private void loadGallery() {
        int access = access();
        int load = ++loads;
        if (access == NONE) {
            showGallery(new ArrayList<>(), access);
            return;
        }
        new Thread(() -> {
            try {
                List<Gallery.Item> items = Gallery.query(this);
                runOnUiThread(() -> {
                    if (load == loads) showGallery(items, access);
                });
            } catch (Exception e) {
                say("Lỗi đọc thư viện: " + e.getMessage());
            }
        }).start();
    }

    private void showGallery(List<Gallery.Item> items, int access) {
        gallery.setItems(items);
        empty.setVisibility(items.isEmpty() ? View.VISIBLE : View.GONE);
        emptyText.setText(access == NONE
                ? "Cho phép LanShare xem ảnh và video để hiện thư viện tại đây.\nKhông có gì được gửi khi bạn chưa bấm Gửi."
                : "Chưa có ảnh hay video nào");
        emptyButton.setVisibility(access == FULL ? View.GONE : View.VISIBLE);
        if (access == PARTIAL && !items.isEmpty())
            status.setText("Đang chỉ thấy một phần thư viện. Cấp quyền đầy đủ trong Cài đặt > Ứng dụng > LanShare.");
        updateSend();
    }

    @Override
    protected void onResume() {
        super.onResume();
        List<String> addresses = new ArrayList<>();
        for (InterfaceAddress a : localAddresses()) addresses.add(a.getAddress().getHostAddress());
        info.setText("Máy này: " + String.join(" / ", addresses) + "   •   PIN nhận: " + pin);
        loadGallery();
    }

    @Override
    protected void onDestroy() {
        try {
            if (server != null) server.close();
        } catch (IOException ignored) {
        }
        if (discovery != null) discovery.close();
        lock.release();
        gallery.close();
        super.onDestroy();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        takeShared(intent);
    }

    /** File được chia sẻ từ app khác (menu Chia sẻ). */
    private void takeShared(Intent intent) {
        String action = intent.getAction();
        if (!Intent.ACTION_SEND.equals(action) && !Intent.ACTION_SEND_MULTIPLE.equals(action)) return;
        ClipData clip = intent.getClipData();
        List<Uri> uris = new ArrayList<>();
        if (clip != null) {
            for (int i = 0; i < clip.getItemCount(); i++) {
                Uri uri = clip.getItemAt(i).getUri();
                // Chỉ nhận content:// để app khác không bắt mình gửi file riêng của LanShare
                if (uri != null && ContentResolver.SCHEME_CONTENT.equals(uri.getScheme())) uris.add(uri);
            }
        }
        if (uris.isEmpty()) return;
        pending.clear();
        pending.addAll(uris);
        updateSend();
        confirmSend();
    }

    @Override
    protected void onActivityResult(int request, int result, Intent data) {
        if (request != 1 || result != RESULT_OK || data == null) return;
        pending.clear();
        ClipData clip = data.getClipData();
        if (clip != null) {
            for (int i = 0; i < clip.getItemCount(); i++) pending.add(clip.getItemAt(i).getUri());
        } else if (data.getData() != null) {
            pending.add(data.getData());
        }
        updateSend();
        confirmSend();
    }

    /** Luôn hỏi lại trước khi gửi. */
    private void confirmSend() {
        List<Uri> files = new ArrayList<>(pending);
        long bytes = 0;
        if (files.isEmpty()) {
            for (Gallery.Item item : gallery.selection()) {
                files.add(item.uri());
                bytes += item.size;
            }
        }
        String target = host.getText().toString().trim();
        String code = peerPin.getText().toString().trim();
        if (files.isEmpty() || sending) return;
        if (target.isEmpty() || !code.matches("\\d{1,9}")) {
            say("Nhập IP và PIN của máy nhận rồi bấm Gửi");
            return;
        }
        String total = bytes > 0 ? " (" + android.text.format.Formatter.formatFileSize(this, bytes) + ")" : "";
        new AlertDialog.Builder(this)
                .setTitle("Gửi " + files.size() + " file" + total + "?")
                .setMessage("Máy nhận: " + target)
                .setPositiveButton("Gửi", (d, w) -> sendAll(target, Integer.parseInt(code), files))
                .setNegativeButton("Huỷ", (d, w) -> {
                    pending.clear();
                    updateSend();
                })
                .show();
    }

    private void sendAll(String target, int code, List<Uri> files) {
        prefs.edit().putString("host", target).putString("peerPin", String.valueOf(code)).apply();
        sending = true;
        updateSend();
        new Thread(() -> {
            int done = 0;
            try {
                for (Uri uri : files) {
                    sendOne(target, code, uri, (done + 1) + "/" + files.size());
                    done++;
                }
                say("Đã gửi " + done + " file");
            } catch (Exception e) {
                say("Lỗi sau khi gửi " + done + "/" + files.size() + " file: " + e.getMessage());
            }
            boolean all = done == files.size();
            runOnUiThread(() -> {
                sending = false;
                // Lỗi thì giữ nguyên lựa chọn để bấm Gửi lại
                if (all) {
                    pending.removeAll(files);
                    gallery.clearSelection();
                }
                updateSend();
            });
        }).start();
    }

    private void sendOne(String target, int code, Uri uri, String order) throws IOException {
        String name = "file";
        long size = -1;
        try (Cursor c = getContentResolver().query(uri, null, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                int n = c.getColumnIndex(OpenableColumns.DISPLAY_NAME);
                int s = c.getColumnIndex(OpenableColumns.SIZE);
                if (n >= 0 && c.getString(n) != null) name = c.getString(n);
                if (s >= 0 && !c.isNull(s)) size = c.getLong(s);
            }
        }
        if (size < 0) throw new IOException("Không đọc được kích thước " + name);
        String sendingText = "Đang gửi " + order + ": " + name;
        runOnUiThread(() -> status.setText(sendingText));
        try (InputStream in = getContentResolver().openInputStream(uri)) {
            Proto.send(target, Proto.TCP_PORT, code, name, size, in, this::progress);
        }
    }

    /** Lưu vào Download/LanShare qua MediaStore, không cần xin quyền bộ nhớ. */
    private class Downloads implements Proto.Sink {
        private Uri uri;

        public OutputStream open(String name) throws IOException {
            ContentValues values = new ContentValues();
            values.put(MediaStore.MediaColumns.DISPLAY_NAME, name);
            values.put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/LanShare");
            values.put(MediaStore.MediaColumns.IS_PENDING, 1);
            uri = getContentResolver().insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values);
            if (uri == null) throw new IOException("Không tạo được file");
            return getContentResolver().openOutputStream(uri);
        }

        public void close(boolean ok) {
            if (!ok) {
                getContentResolver().delete(uri, null, null);
                return;
            }
            ContentValues values = new ContentValues();
            values.put(MediaStore.MediaColumns.IS_PENDING, 0);
            getContentResolver().update(uri, values, null, null);
        }
    }

    private void listen() {
        try {
            server = new ServerSocket(Proto.TCP_PORT);
            while (!isDestroyed()) {
                Socket client = server.accept();
                new Thread(() -> {
                    try {
                        say("Đã nhận " + Proto.receive(client, pin, new Downloads(), this::progress));
                        runOnUiThread(this::loadGallery);
                    } catch (Exception e) {
                        say("Lỗi: " + e.getMessage());
                    }
                }).start();
            }
        } catch (IOException e) {
            if (!isDestroyed()) say("Không nhận file được: " + e.getMessage());
        }
    }

    private static List<InterfaceAddress> localAddresses() {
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

    private void answerDiscovery() {
        try {
            discovery = new DatagramSocket(Proto.UDP_PORT);
            byte[] reply = ("LANSHARE!" + Build.MODEL).getBytes(StandardCharsets.UTF_8);
            while (!isDestroyed()) {
                DatagramPacket packet = new DatagramPacket(new byte[64], 64);
                discovery.receive(packet);
                if (!"LANSHARE?".equals(text(packet))) continue;
                discovery.send(new DatagramPacket(reply, reply.length, packet.getSocketAddress()));
            }
        } catch (IOException e) {
            if (!isDestroyed()) say("Máy khác sẽ không tự tìm thấy máy này: " + e.getMessage());
        }
    }

    private static String text(DatagramPacket p) {
        return new String(p.getData(), 0, p.getLength(), StandardCharsets.UTF_8);
    }

    private void discover() {
        say("Đang tìm...");
        Map<String, String> found = new LinkedHashMap<>();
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
                    if (answer.startsWith("LANSHARE!") && !packet.getAddress().equals(local.getAddress()))
                        found.put(packet.getAddress().getHostAddress(), answer.substring(9));
                }
            } catch (IOException ignored) { // hết thời gian chờ
            }
        }
        for (Map.Entry<String, String> device : found.entrySet())
            say("Thấy " + device.getValue() + " (" + device.getKey() + ")");
        if (found.isEmpty()) say("Không thấy máy nào. Hãy mở app bên kia, hoặc nhập IP bằng tay.");
        else runOnUiThread(() -> host.setText(found.keySet().iterator().next()));
    }

    private void say(String text) {
        runOnUiThread(() -> {
            history.add(0, text);
            status.setText(text);
        });
    }

    private void progress(int percent) {
        runOnUiThread(() -> bar.setProgress(percent));
    }
}
