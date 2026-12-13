package vn.spduy.lanshare;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.content.res.Configuration;
import android.database.Cursor;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.Handler;
import android.os.Looper;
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
import java.util.concurrent.atomic.AtomicInteger;

public class MainActivity extends Activity {
    // Giống app trên máy tính; -1 = mỗi lần mở app, số dương là số phút
    private static final int[] INTERVALS = {0, -1, 10, 60, 1440};
    private static final String[] INTERVAL_NAMES = {"Không tự đổi", "Mỗi lần mở app", "10 phút", "1 giờ", "1 ngày"};
    private static final String[] THEMES = {"Theo hệ thống", "Sáng", "Tối"};
    /** Giữ lại khi màn hình được dựng lại để đổi sáng/tối. */
    private static final List<String> history = new ArrayList<>();

    private final Handler clock = new Handler(Looper.getMainLooper());
    private final Runnable tick = this::tick;
    private TextView pinView, intervalView;
    private LinearLayout saved;
    private Peers book;
    private volatile long lastReceive;
    private final AtomicInteger receiving = new AtomicInteger();
    /** File nhận từ menu Chia sẻ hoặc nút "File khác", chờ gửi. */
    private final List<Uri> pending = new ArrayList<>();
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
    private volatile int pin;

    /** Ép sáng hoặc tối theo lựa chọn của người dùng. */
    @Override
    protected void attachBaseContext(Context base) {
        int theme = base.getSharedPreferences("MainActivity", MODE_PRIVATE).getInt("theme", 0);
        if (theme != 0) {
            Configuration forced = new Configuration();
            forced.fontScale = 0; // giữ nguyên cỡ chữ của máy
            forced.uiMode = theme == 2 ? Configuration.UI_MODE_NIGHT_YES : Configuration.UI_MODE_NIGHT_NO;
            base = base.createConfigurationContext(forced);
        }
        super.attachBaseContext(base);
    }

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        prefs = getPreferences(MODE_PRIVATE);
        pin = prefs.getInt("pin", 0);
        if (pin == 0 || (state == null && prefs.getInt("interval", 0) == -1) || due()) newPin();
        try {
            book = new Peers(new File(getFilesDir(), "peers.txt"), Build.MODEL);
        } catch (IOException e) {
            throw new IllegalStateException(e);
        }
        prefs.edit().remove("peerPin").apply(); // bản cũ lưu PIN, giờ dùng khoá ghép đôi
        buildUi();
        book.onChanged(() -> runOnUiThread(this::showPeers));
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);

        // Không có khoá này nhiều máy Android bỏ qua gói broadcast, laptop sẽ không tìm thấy
        lock = getApplicationContext().getSystemService(WifiManager.class).createMulticastLock("lanshare");
        lock.acquire();
        new Thread(this::listen).start();
        new Thread(this::answerDiscovery).start();
        // Dựng lại màn hình thì không hỏi gửi lại file đã chia sẻ
        if (state == null) {
            takeShared(getIntent());
            if (access() == NONE) requestMedia();
        }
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
        button.setBackground(rounded(filled ? R.color.fill : R.color.soft, 12));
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

    private TextView caption(String text) {
        TextView view = label(text, 12, R.color.accent);
        view.setTypeface(Typeface.DEFAULT_BOLD);
        return view;
    }

    private LinearLayout card(LinearLayout root) {
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setBackground(rounded(R.color.card, 16));
        card.setPadding(dp(14), dp(8), dp(10), dp(6));
        LinearLayout.LayoutParams margins = size(-1, -2, 0);
        margins.setMargins(dp(12), dp(8), dp(12), 0);
        root.addView(card, margins);
        return card;
    }

    private void buildUi() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setFitsSystemWindows(true);
        root.setFocusableInTouchMode(true);

        LinearLayout header = row();
        header.setPadding(dp(16), dp(10), dp(8), 0);
        ImageView logo = new ImageView(this);
        logo.setImageResource(R.drawable.icon);
        LinearLayout.LayoutParams square = size(dp(32), dp(32), 0);
        square.setMarginEnd(dp(8));
        header.addView(logo, square);
        TextView title = label("LanShare", 24, R.color.text);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        header.addView(title, size(0, -2, 1));
        header.addView(chip("Giao diện", v -> chooseTheme()));
        header.addView(chip("Lịch sử", v -> showHistory()));
        root.addView(header);

        LinearLayout mine = card(root);
        info = caption("MÁY NÀY");
        mine.addView(info);
        LinearLayout pinRow = row();
        pinView = label("", 28, R.color.accent);
        pinView.setTypeface(Typeface.DEFAULT_BOLD);
        pinRow.addView(pinView, size(0, -2, 1));
        pinRow.addView(button("Đổi PIN", false, v -> changePin("Đã đổi PIN")), size(-2, dp(40), 0));
        mine.addView(pinRow);
        intervalView = label("", 13, R.color.sub);
        intervalView.setPadding(0, dp(4), 0, dp(4));
        intervalView.setOnClickListener(v -> chooseInterval());
        mine.addView(intervalView);
        showPin();

        LinearLayout target = card(root);
        target.addView(caption("GỬI ĐẾN"));
        saved = row();
        HorizontalScrollView strip = new HorizontalScrollView(this);
        strip.setHorizontalScrollBarEnabled(false);
        strip.addView(saved);
        target.addView(strip);
        LinearLayout peer = row();
        host = input("IP máy nhận", InputType.TYPE_CLASS_PHONE, "host");
        peerPin = input("PIN (lần đầu)", InputType.TYPE_CLASS_NUMBER, "peerPin");
        peer.addView(host, size(0, -2, 3));
        peer.addView(peerPin, size(0, -2, 2));
        peer.addView(button("Tìm", false, v -> new Thread(this::discover).start()), size(-2, dp(42), 0));
        target.addView(peer);
        showPeers();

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
        shownNight = getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK;
        showTab(Gallery.ALL);
    }

    /** Thiết bị đã lưu: chạm để chọn, giữ để quên. */
    private void showPeers() {
        saved.removeAllViews();
        String current = host == null ? "" : host.getText().toString().trim();
        for (Peers.Peer peer : book.all()) {
            TextView item = chip(peer.name, v -> {
                host.setText(peer.ip);
                peerPin.setText("");
                showPeers();
            });
            item.setBackground(rounded(peer.ip.equals(current) ? R.color.soft : R.color.bg, 18));
            item.setOnLongClickListener(v -> {
                new AlertDialog.Builder(this).setTitle("Quên " + peer.name + "?")
                        .setMessage("Hai máy sẽ phải nhập PIN lại.")
                        .setPositiveButton("Quên", (d, w) -> {
                            try {
                                book.forget(peer.id);
                            } catch (IOException e) {
                                say("Lỗi: " + e.getMessage());
                            }
                        })
                        .setNegativeButton("Huỷ", null).show();
                return true;
            });
            LinearLayout.LayoutParams space = size(-2, -2, 0);
            space.setMargins(0, dp(6), dp(6), 0);
            saved.addView(item, space);
        }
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

    private boolean due() {
        int minutes = prefs.getInt("interval", 0);
        return minutes > 0 && System.currentTimeMillis() - prefs.getLong("pinSetAt", 0) >= minutes * 60000L;
    }

    private void newPin() {
        pin = 100000 + new SecureRandom().nextInt(900000);
        prefs.edit().putInt("pin", pin).putLong("pinSetAt", System.currentTimeMillis()).apply();
        Proto.resetFails();
    }

    private void changePin(String message) {
        newPin();
        showPin();
        say(message);
    }

    private void showPin() {
        String code = String.valueOf(pin);
        pinView.setText(code.substring(0, 3) + " " + code.substring(3));
        int minutes = prefs.getInt("interval", 0);
        for (int i = 0; i < INTERVALS.length; i++)
            if (INTERVALS[i] == minutes) intervalView.setText("Tự đổi PIN: " + INTERVAL_NAMES[i] + "  ▾");
    }

    /** Đến hạn thì đổi PIN, nhưng không đổi giữa chừng một loạt file đang nhận. */
    private void tick() {
        clock.removeCallbacks(tick);
        if (due() && receiving.get() == 0 && System.currentTimeMillis() - lastReceive > 60000) changePin("PIN đã tự đổi");
        clock.postDelayed(tick, 5000);
    }

    private void chooseInterval() {
        int current = 0;
        for (int i = 0; i < INTERVALS.length; i++)
            if (INTERVALS[i] == prefs.getInt("interval", 0)) current = i;
        new AlertDialog.Builder(this).setTitle("Tự đổi PIN")
                .setSingleChoiceItems(INTERVAL_NAMES, current, (dialog, which) -> {
                    prefs.edit().putInt("interval", INTERVALS[which]).apply();
                    showPin();
                    tick();
                    dialog.dismiss();
                }).show();
    }

    private boolean busy() {
        return sending || receiving.get() > 0;
    }

    private void chooseTheme() {
        new AlertDialog.Builder(this).setTitle("Giao diện")
                .setSingleChoiceItems(THEMES, prefs.getInt("theme", 0), (dialog, which) -> {
                    dialog.dismiss();
                    if (which == prefs.getInt("theme", 0)) return;
                    // Dựng lại màn hình sẽ ngắt việc đang truyền
                    if (busy()) {
                        say("Đợi truyền file xong rồi đổi giao diện");
                        return;
                    }
                    prefs.edit().putInt("theme", which).apply();
                    recreate();
                }).show();
    }

    @Override
    public void onConfigurationChanged(Configuration config) {
        super.onConfigurationChanged(config);
        // Hệ thống chuyển sáng/tối trong lúc app đang mở
        int night = getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK;
        if (prefs.getInt("theme", 0) == 0 && night != shownNight && !busy()) recreate();
    }

    private int shownNight;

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
        info.setText("MÁY NÀY  •  " + String.join(" / ", addresses));
        tick();
        loadGallery();
    }

    @Override
    protected void onPause() {
        clock.removeCallbacks(tick);
        super.onPause();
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
        if (target.isEmpty() || !code.matches("\\d{0,9}")) {
            say("Chọn thiết bị đã lưu, hoặc nhập IP và PIN của máy nhận");
            return;
        }
        String total = bytes > 0 ? " (" + android.text.format.Formatter.formatFileSize(this, bytes) + ")" : "";
        new AlertDialog.Builder(this)
                .setTitle("Gửi " + files.size() + " file" + total + "?")
                .setMessage("Máy nhận: " + target)
                .setPositiveButton("Gửi", (d, w) -> sendAll(target, code.isEmpty() ? 0 : Integer.parseInt(code), files))
                .setNegativeButton("Huỷ", (d, w) -> {
                    pending.clear();
                    updateSend();
                })
                .show();
    }

    private void sendAll(String target, int code, List<Uri> files) {
        prefs.edit().putString("host", target).apply();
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
                    peerPin.setText(""); // đã ghép đôi, không cần PIN nữa
                    showPeers();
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
            Proto.send(target, Proto.TCP_PORT, code, name, size, in, book, this::progress);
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
                    receiving.incrementAndGet();
                    try {
                        say("Đã nhận " + Proto.receive(client, pin, new Downloads(), book, this::progress));
                        runOnUiThread(this::loadGallery);
                    } catch (Exception e) {
                        say("Lỗi: " + e.getMessage());
                    } finally {
                        lastReceive = System.currentTimeMillis();
                        receiving.decrementAndGet();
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
            byte[] reply = ("LANSHARE!" + book.myId + Build.MODEL).getBytes(StandardCharsets.UTF_8);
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
        String[] preferred = {null};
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
                        String ipText = packet.getAddress().getHostAddress();
                        String id = answer.substring(9, 41);
                        found.put(ipText, answer.substring(41));
                        book.seen(id, answer.substring(41), ipText); // máy đã lưu đổi IP thì cập nhật
                        if (book.key(id) != null) preferred[0] = ipText;
                    }
                }
            } catch (IOException ignored) { // hết thời gian chờ
            }
        }
        for (Map.Entry<String, String> device : found.entrySet())
            say("Thấy " + device.getValue() + " (" + device.getKey() + ")");
        if (found.isEmpty()) say("Không thấy máy nào. Hãy mở app bên kia, hoặc nhập IP bằng tay.");
        else runOnUiThread(() -> {
            host.setText(preferred[0] != null ? preferred[0] : found.keySet().iterator().next());
            showPeers();
        });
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
