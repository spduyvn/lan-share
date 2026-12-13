package vn.spduy.lanshare;

import android.app.Activity;
import android.content.ClipData;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Intent;
import android.content.SharedPreferences;
import android.database.Cursor;
import android.net.Uri;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.text.InputType;
import android.view.View;
import android.view.WindowManager;
import android.widget.*;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.util.*;

public class MainActivity extends Activity {
    private final List<Uri> pending = new ArrayList<>();
    private EditText host, peerPin;
    private Button send;
    private ProgressBar bar;
    private TextView info, log;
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
    }

    private void buildUi() {
        int pad = (int) (16 * getResources().getDisplayMetrics().density);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(pad, pad, pad, pad);

        info = new TextView(this);
        info.setTextSize(18);
        root.addView(info);
        host = input("IP máy nhận", InputType.TYPE_CLASS_PHONE);
        host.setText(prefs.getString("host", ""));
        root.addView(host);
        root.addView(button("Tìm máy", v -> new Thread(this::discover).start()));
        peerPin = input("PIN máy nhận", InputType.TYPE_CLASS_NUMBER);
        peerPin.setText(prefs.getString("peerPin", ""));
        root.addView(peerPin);
        send = button("Chọn file để gửi", v -> {
            if (pending.isEmpty()) {
                Intent pick = new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                        .setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
                startActivityForResult(pick, 1);
            } else {
                sendPending();
            }
        });
        root.addView(send);
        bar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        root.addView(bar);
        log = new TextView(this);
        root.addView(log);

        ScrollView scroll = new ScrollView(this);
        scroll.setFitsSystemWindows(true);
        scroll.addView(root);
        setContentView(scroll);
    }

    private EditText input(String hint, int type) {
        EditText field = new EditText(this);
        field.setHint(hint);
        field.setInputType(type);
        return field;
    }

    private Button button(String text, View.OnClickListener click) {
        Button button = new Button(this);
        button.setText(text);
        button.setOnClickListener(click);
        return button;
    }

    @Override
    protected void onResume() {
        super.onResume();
        List<String> addresses = new ArrayList<>();
        for (InterfaceAddress a : localAddresses()) addresses.add(a.getAddress().getHostAddress());
        info.setText("Máy này: " + String.join(" / ", addresses) + "\nPIN nhận file: " + pin);
    }

    @Override
    protected void onDestroy() {
        try {
            if (server != null) server.close();
        } catch (IOException ignored) {
        }
        if (discovery != null) discovery.close();
        lock.release();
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
        send.setText("Gửi " + uris.size() + " file đã chia sẻ");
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
        sendPending();
    }

    private void sendPending() {
        String target = host.getText().toString().trim();
        String code = peerPin.getText().toString().trim();
        if (target.isEmpty() || !code.matches("\\d{1,9}")) {
            say("Nhập IP và PIN của máy nhận trước");
            send.setText("Gửi " + pending.size() + " file đã chọn");
            return;
        }
        prefs.edit().putString("host", target).putString("peerPin", code).apply();
        List<Uri> files = new ArrayList<>(pending);
        pending.clear();
        send.setText("Chọn file để gửi");
        new Thread(() -> {
            for (Uri uri : files) {
                try {
                    sendOne(target, Integer.parseInt(code), uri);
                } catch (Exception e) {
                    say("Lỗi: " + e.getMessage());
                    break;
                }
            }
        }).start();
    }

    private void sendOne(String target, int code, Uri uri) throws IOException {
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
        say("Đang gửi " + name);
        try (InputStream in = getContentResolver().openInputStream(uri)) {
            Proto.send(target, Proto.TCP_PORT, code, name, size, in, this::progress);
        }
        say("Đã gửi " + name);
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
        runOnUiThread(() -> log.setText(text + "\n" + log.getText()));
    }

    private void progress(int percent) {
        runOnUiThread(() -> bar.setProgress(percent));
    }
}
