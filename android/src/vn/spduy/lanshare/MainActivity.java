package vn.spduy.lanshare;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.ContentResolver;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.content.res.Configuration;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.provider.Settings;
import android.text.InputType;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.view.WindowManager;
import android.widget.*;

import java.io.IOException;
import java.net.InterfaceAddress;
import java.util.*;
import java.util.function.Consumer;

public class MainActivity extends Activity implements Node.Listener {
    // Giống app trên máy tính; -1 = mỗi lần mở app, số dương là số phút
    private static final int[] INTERVALS = {0, -1, 10, 60, 1440};
    private static final String[] INTERVAL_NAMES = {"Không tự đổi", "Mỗi lần mở app", "10 phút", "1 giờ", "1 ngày"};
    private static final String[] THEMES = {"Theo hệ thống", "Sáng", "Tối"};
    private static final int NONE = 0, PARTIAL = 1, FULL = 2;

    /** File nhận từ menu Chia sẻ hoặc nút "File khác", chờ gửi. */
    private final List<Uri> pending = new ArrayList<>();
    private final TextView[] tabs = new TextView[3];
    private Node node;
    private SharedPreferences prefs;
    private EditText host, peerPin;
    private Button send;
    private ProgressBar bar;
    private TextView info, status, selectAll, emptyText, pinView, intervalView, backgroundView, cancel;
    private Button emptyButton;
    private LinearLayout empty, saved;
    private Gallery gallery;
    private int loads, shownNight, seenSent;

    /** Ép sáng hoặc tối theo lựa chọn của người dùng. */
    @Override
    protected void attachBaseContext(Context base) {
        SharedPreferences saved = base.getSharedPreferences("MainActivity", MODE_PRIVATE);
        Lang.english = saved.getBoolean("english", false);
        int theme = saved.getInt("theme", 0);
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
        node = Node.get(this);
        prefs = node.prefs;
        seenSent = node.sentCount;
        if (state == null && prefs.getInt("interval", 0) == -1 && !node.busy()) node.newPin();
        buildUi();
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        startNode();
        // Dựng lại màn hình thì không hỏi gửi lại file đã chia sẻ
        if (state == null) {
            takeShared(getIntent());
            if (access() == NONE || (!prefs.getBoolean("askedNotify", false) && !notifyAllowed())) requestAccess();
        }
    }

    private void startNode() {
        node.start();
        if (node.background()) startForegroundService(new Intent(this, ReceiveService.class));
    }

    // ----- Dựng giao diện -----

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
        TextView view = label(text, 13, R.color.text);
        view.setPadding(dp(10), dp(7), dp(10), dp(7));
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
        button.setMinWidth(0);
        button.setMinimumWidth(0);
        button.setPadding(dp(14), 0, dp(14), 0);
        button.setOnClickListener(click);
        return button;
    }

    private EditText input(String hint, int type) {
        EditText field = new EditText(this);
        field.setHint(hint);
        field.setInputType(type);
        field.setTextSize(16);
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
        header.addView(chip(Lang.t("Cài đặt"), v -> showSettings()));
        header.addView(chip(Lang.t("Lịch sử"), v -> showHistory()));
        root.addView(header);

        LinearLayout mine = card(root);
        info = caption(Lang.t("MÁY NÀY"));
        mine.addView(info);
        LinearLayout pinRow = row();
        pinView = label("", 28, R.color.accent);
        pinView.setTypeface(Typeface.DEFAULT_BOLD);
        pinRow.addView(pinView, size(0, -2, 1));
        pinRow.addView(button(Lang.t("Đổi PIN"), false, v -> {
            node.newPin();
            node.say(Lang.t("Đã đổi PIN"));
        }), size(-2, dp(40), 0));
        mine.addView(pinRow);
        LinearLayout options = row();
        intervalView = label("", 13, R.color.sub);
        intervalView.setPadding(0, dp(6), 0, dp(4));
        intervalView.setOnClickListener(v -> chooseInterval());
        options.addView(intervalView, size(0, -2, 1));
        backgroundView = label("", 13, R.color.sub);
        backgroundView.setPadding(dp(8), dp(6), 0, dp(4));
        backgroundView.setOnClickListener(v -> toggleBackground());
        options.addView(backgroundView);
        mine.addView(options);

        LinearLayout target = card(root);
        LinearLayout title2 = row();
        title2.addView(caption(Lang.t("GỬI ĐẾN")), size(0, -2, 1));
        TextView scan = chip(Lang.t("⌗ Quét QR"), v -> startActivityForResult(new Intent(this, ScanActivity.class), 3));
        scan.setTextColor(getColor(R.color.accent));
        scan.setBackground(rounded(R.color.soft, 18));
        title2.addView(scan);
        target.addView(title2);
        saved = row();
        HorizontalScrollView strip = new HorizontalScrollView(this);
        strip.setHorizontalScrollBarEnabled(false);
        strip.addView(saved);
        target.addView(strip);
        LinearLayout peer = row();
        host = input(Lang.t("IP máy nhận"), InputType.TYPE_CLASS_PHONE);
        host.setText(prefs.getString("host", ""));
        peerPin = input(Lang.t("PIN (lần đầu)"), InputType.TYPE_CLASS_NUMBER);
        peer.addView(host, size(0, -2, 3));
        peer.addView(peerPin, size(0, -2, 2));
        peer.addView(button(Lang.t("Tìm"), false, v -> node.discover(ip -> {
            host.setText(ip);
            prefs.edit().putString("host", ip).apply();
            showPeers();
        })), size(-2, dp(42), 0));
        target.addView(peer);

        LinearLayout filters = row();
        filters.setPadding(dp(12), dp(8), dp(12), dp(8));
        String[] names = {Lang.t("Tất cả"), Lang.t("Ảnh"), Lang.t("Video")};
        for (int i = 0; i < names.length; i++) {
            int filter = i;
            tabs[i] = chip(names[i], v -> showTab(filter));
            filters.addView(tabs[i]);
        }
        filters.addView(new View(this), size(0, 0, 1));
        TextView fresh = chip(Lang.t("Chưa gửi"), v -> selectUnsent());
        fresh.setTextColor(getColor(R.color.accent));
        filters.addView(fresh);
        selectAll = chip(Lang.t("Chọn hết"), v -> {
            gallery.toggleAll();
            updateSend();
        });
        selectAll.setTextColor(getColor(R.color.accent));
        filters.addView(selectAll);
        root.addView(filters);

        gallery = new Gallery(this);
        FrameLayout content = new FrameLayout(this);
        GridView grid = new GridView(this);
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
        emptyButton = button(Lang.t("Cho phép truy cập"), true, v -> requestAccess());
        empty.addView(emptyButton, size(-2, dp(44), 0));
        content.addView(empty);
        root.addView(content, size(-1, 0, 1));

        LinearLayout bottom = new LinearLayout(this);
        bottom.setOrientation(LinearLayout.VERTICAL);
        bottom.setBackgroundColor(getColor(R.color.card));
        bottom.setPadding(dp(12), dp(6), dp(12), dp(10));
        LinearLayout statusRow = row();
        status = label("", 13, R.color.sub);
        status.setSingleLine();
        status.setEllipsize(TextUtils.TruncateAt.END);
        status.setOnClickListener(v -> showHistory());
        statusRow.addView(status, size(0, -2, 1));
        cancel = chip(Lang.t("Huỷ"), v -> node.cancel());
        cancel.setTextColor(getColor(R.color.accent));
        cancel.setPadding(dp(12), 0, dp(4), 0);
        statusRow.addView(cancel);
        bottom.addView(statusRow);
        bar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        bottom.addView(bar, size(-1, -2, 0));
        LinearLayout actions = row();
        actions.addView(button(Lang.t("File khác"), false, v -> {
            Intent pick = new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                    .setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
            startActivityForResult(pick, 1);
        }), size(-2, dp(48), 0));
        LinearLayout.LayoutParams gap = size(-2, dp(48), 0);
        gap.setMarginStart(dp(8));
        actions.addView(button(Lang.t("Văn bản"), false, v -> composeText(null)), gap);
        send = button(Lang.t("Gửi"), true, v -> confirmSend());
        LinearLayout.LayoutParams wide = size(0, dp(48), 1);
        wide.setMarginStart(dp(8));
        actions.addView(send, wide);
        bottom.addView(actions);
        root.addView(bottom);

        setContentView(root);
        shownNight = getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK;
        showTab(Gallery.ALL);
        changed();
    }

    // ----- Cập nhật theo trạng thái của Node -----

    @Override
    public void changed() {
        String code = String.valueOf(node.pin);
        pinView.setText(code.length() == 6 ? code.substring(0, 3) + " " + code.substring(3) : "");
        int minutes = prefs.getInt("interval", 0);
        for (int i = 0; i < INTERVALS.length; i++)
            if (INTERVALS[i] == minutes) intervalView.setText(Lang.t("Tự đổi PIN: ") + Lang.t(INTERVAL_NAMES[i]) + " ▾");
        backgroundView.setText(Lang.t("Nhận nền: ") + (node.background() ? Lang.t("Bật") : Lang.t("Tắt")) + " ▾");
        status.setText(node.status);
        boolean busy = node.busy();
        cancel.setVisibility(busy ? View.VISIBLE : View.GONE);
        bar.setVisibility(busy ? View.VISIBLE : View.GONE);
        bar.setProgress(node.percent);
        if (seenSent != node.sentCount) {
            seenSent = node.sentCount;
            peerPin.setText(""); // đã ghép đôi, không cần PIN nữa
        }
        if (node.pairedHost != null) {
            host.setText(node.pairedHost);
            node.pairedHost = null;
        }
        showPeers();
    }

    @Override
    public void received() {
        loadGallery();
    }

    /** Thiết bị đã lưu: chạm để chọn, giữ để quên. */
    private void showPeers() {
        saved.removeAllViews();
        String current = host.getText().toString().trim();
        for (Peers.Peer peer : node.book.all()) {
            TextView item = chip(peer.name, v -> {
                host.setText(peer.ip);
                peerPin.setText("");
                prefs.edit().putString("host", peer.ip).apply();
                showPeers();
            });
            item.setBackground(rounded(peer.ip.equals(current) ? R.color.soft : R.color.bg, 18));
            item.setOnLongClickListener(v -> {
                new AlertDialog.Builder(this).setTitle(Lang.t("Quên ") + peer.name + "?")
                        .setMessage(Lang.t("Hai máy sẽ phải nhập PIN lại."))
                        .setPositiveButton(Lang.t("Quên"), (d, w) -> {
                            try {
                                node.book.forget(peer.id);
                            } catch (IOException e) {
                                node.say(Lang.t("Lỗi: ") + e.getMessage());
                            }
                        })
                        .setNegativeButton(Lang.t("Huỷ"), null).show();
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
        send.setText(count == 0 ? Lang.t("Chọn ảnh") : Lang.t("Gửi ") + count + Lang.t(" file"));
        send.setEnabled(count > 0);
        send.setAlpha(send.isEnabled() ? 1f : 0.5f);
        selectAll.setText(gallery.allSelected() ? Lang.t("Bỏ chọn") : Lang.t("Chọn hết"));
    }

    // ----- Hộp thoại -----

    private void showHistory() {
        new AlertDialog.Builder(this).setTitle(Lang.t("Lịch sử"))
                .setMessage(node.history.isEmpty() ? Lang.t("Chưa có gì") : String.join("\n\n", node.history))
                .setPositiveButton(Lang.t("Đóng"), null).show();
    }

    private void chooseInterval() {
        int current = 0;
        for (int i = 0; i < INTERVALS.length; i++)
            if (INTERVALS[i] == prefs.getInt("interval", 0)) current = i;
        new AlertDialog.Builder(this).setTitle(Lang.t("Tự đổi PIN"))
                .setSingleChoiceItems(Lang.all(INTERVAL_NAMES), current, (dialog, which) -> {
                    prefs.edit().putInt("interval", INTERVALS[which]).apply();
                    node.tick();
                    changed();
                    dialog.dismiss();
                }).show();
    }

    private String version() {
        try {
            return getPackageManager().getPackageInfo(getPackageName(), 0).versionName;
        } catch (PackageManager.NameNotFoundException e) {
            return "?";
        }
    }

    private void showSettings() {
        String[] items = {
                Lang.t("Giao diện: ") + Lang.t(THEMES[prefs.getInt("theme", 0)]),
                Lang.t("Hỏi trước khi nhận: ") + (prefs.getBoolean("ask", false) ? Lang.t("Bật") : Lang.t("Tắt")),
                Lang.t("Cho laptop duyệt ảnh: ") + (prefs.getBoolean("browse", false) ? Lang.t("Bật") : Lang.t("Tắt")),
                "Ngôn ngữ / Language: " + (Lang.english ? "English" : "Tiếng Việt"),
                Lang.t("Phiên bản ") + version()};
        new AlertDialog.Builder(this).setTitle(Lang.t("Cài đặt"))
                .setItems(items, (dialog, which) -> {
                    if (which == 0) chooseTheme();
                    else if (which == 1) {
                        boolean on = !prefs.getBoolean("ask", false);
                        prefs.edit().putBoolean("ask", on).apply();
                        node.say(on ? Lang.t("Từ giờ sẽ hỏi trước khi nhận") : Lang.t("Nhận luôn, không hỏi"));
                        if (on && !notifyAllowed()) requestAccess();
                    } else if (which == 2) toggleBrowse();
                    else if (which == 3) chooseLanguage();
                })
                .setPositiveButton(Lang.t("Đóng"), null).show();
    }

    private void chooseLanguage() {
        new AlertDialog.Builder(this).setTitle("Ngôn ngữ / Language")
                .setSingleChoiceItems(new String[]{"Tiếng Việt", "English"}, Lang.english ? 1 : 0, (dialog, which) -> {
                    dialog.dismiss();
                    if ((which == 1) == Lang.english) return;
                    prefs.edit().putBoolean("english", which == 1).apply();
                    Lang.english = which == 1;
                    node.status = "";
                    recreate();
                }).show();
    }

    private void toggleBrowse() {
        if (prefs.getBoolean("browse", false)) {
            prefs.edit().putBoolean("browse", false).apply();
            node.say(Lang.t("Đã tắt cho laptop duyệt ảnh"));
            return;
        }
        new AlertDialog.Builder(this).setTitle(Lang.t("Cho laptop duyệt ảnh?"))
                .setMessage(Lang.t("Máy đã ghép đôi sẽ xem và tải được toàn bộ ảnh, video trên điện thoại này ")
                        + Lang.t("mà không cần bạn bấm gì. Hãy tắt khi không dùng."))
                .setPositiveButton(Lang.t("Bật"), (d, w) -> {
                    prefs.edit().putBoolean("browse", true).apply();
                    if (access() != FULL) requestAccess();
                    node.say(Lang.t("Laptop đã ghép đôi có thể duyệt ảnh"));
                })
                .setNegativeButton(Lang.t("Huỷ"), null).show();
    }

    @Override
    public void ask(String question, String yes, Consumer<Boolean> answer) {
        new AlertDialog.Builder(this).setMessage(question).setCancelable(false)
                .setPositiveButton(yes, (d, w) -> answer.accept(true))
                .setNegativeButton(Lang.t("Từ chối"), (d, w) -> answer.accept(false))
                .show();
    }

    /** Mở từ mã QR của laptop: lanshare://pair?h=IP&p=PIN */
    private boolean takePairing(Intent intent) {
        Uri link = intent.getData();
        if (!Intent.ACTION_VIEW.equals(intent.getAction()) || link == null || !"lanshare".equals(link.getScheme()))
            return false;
        confirmPairing(link.getQueryParameter("h"), link.getQueryParameter("p"));
        return true;
    }

    /** Liên kết có thể đến từ trang web hay mã QR bất kỳ: chỉ nhận địa chỉ mạng nội bộ và luôn hỏi lại. */
    private void confirmPairing(String target, String code) {
        if (target == null || code == null || !code.matches("\\d{6}")
                || !target.matches("(10\\.|192\\.168\\.|172\\.(1[6-9]|2\\d|3[01])\\.)[0-9.]+")) {
            node.say(Lang.t("Liên kết ghép đôi không hợp lệ"));
            return;
        }
        new AlertDialog.Builder(this).setTitle(Lang.t("Ghép đôi?"))
                .setMessage(Lang.t("Ghép đôi với máy tại ") + target + Lang.t(". Sau đó hai máy gửi file cho nhau không cần PIN.\n\n")
                        + Lang.t("Chỉ đồng ý nếu bạn vừa quét mã trên máy của mình."))
                .setPositiveButton(Lang.t("Ghép đôi"), (d, w) -> node.pair(target, Integer.parseInt(code)))
                .setNegativeButton(Lang.t("Huỷ"), null).show();
    }

    private void chooseTheme() {
        new AlertDialog.Builder(this).setTitle(Lang.t("Giao diện"))
                .setSingleChoiceItems(Lang.all(THEMES), prefs.getInt("theme", 0), (dialog, which) -> {
                    dialog.dismiss();
                    if (which == prefs.getInt("theme", 0)) return;
                    prefs.edit().putInt("theme", which).apply();
                    recreate();
                }).show();
    }

    private void toggleBackground() {
        boolean on = !node.background();
        new AlertDialog.Builder(this).setTitle(on ? Lang.t("Bật nhận nền?") : Lang.t("Tắt nhận nền?"))
                .setMessage(on ? Lang.t("App nhận được file cả khi không mở, kèm một thông báo thường trực.")
                        : Lang.t("App chỉ nhận file khi đang mở."))
                .setPositiveButton(on ? Lang.t("Bật") : Lang.t("Tắt"), (d, w) -> {
                    prefs.edit().putBoolean("background", on).apply();
                    if (on) {
                        startNode();
                        if (!notifyAllowed()) requestAccess();
                    } else stopService(new Intent(this, ReceiveService.class));
                    changed();
                })
                .setNegativeButton(Lang.t("Huỷ"), null).show();
    }

    /** Gõ hoặc dán văn bản, đường link để gửi sang clipboard máy kia. */
    private void composeText(String initial) {
        EditText field = new EditText(this);
        field.setMinLines(3);
        field.setGravity(Gravity.TOP);
        field.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_MULTI_LINE);
        field.setHint(Lang.t("Nội dung sẽ vào clipboard máy nhận"));
        if (initial != null) field.setText(initial);
        else {
            ClipData clip = getSystemService(ClipboardManager.class).getPrimaryClip();
            if (clip != null && clip.getItemCount() > 0 && clip.getItemAt(0).getText() != null)
                field.setText(clip.getItemAt(0).getText());
        }
        new AlertDialog.Builder(this).setTitle(Lang.t("Gửi văn bản")).setView(field)
                .setPositiveButton(Lang.t("Gửi"), (d, w) -> {
                    Node.Outgoing item = new Node.Outgoing();
                    item.text = field.getText().toString();
                    if (item.text.isEmpty()) return;
                    if (item.text.length() > Proto.MAX_TEXT / 3) node.say(Lang.t("Văn bản quá dài"));
                    else send(Collections.singletonList(item), () -> {
                    });
                })
                .setNegativeButton(Lang.t("Huỷ"), null).show();
    }

    /** Gửi tới máy đang chọn. */
    private void send(List<Node.Outgoing> items, Runnable onSuccess) {
        String target = host.getText().toString().trim();
        String code = peerPin.getText().toString().trim();
        if (target.isEmpty() || !code.matches("\\d{0,9}")) {
            node.say(Lang.t("Chọn thiết bị đã lưu, hoặc nhập IP và PIN của máy nhận"));
            return;
        }
        prefs.edit().putString("host", target).apply();
        node.send(target, code.isEmpty() ? 0 : Integer.parseInt(code), items, onSuccess);
    }

    /** Chọn mọi ảnh, video chưa từng gửi tới máy đang chọn. */
    private void selectUnsent() {
        String target = host.getText().toString().trim();
        for (Peers.Peer peer : node.book.all()) {
            if (!peer.ip.equals(target)) continue;
            pending.clear();
            int count = gallery.selectUnsent(node.sentTo(peer.id));
            updateSend();
            node.say(count == 0 ? Lang.t("Không còn ảnh nào chưa gửi tới ") + peer.name
                    : Lang.t("Đã chọn ") + count + Lang.t(" mục chưa gửi tới ") + peer.name);
            if (count > 0) confirmSend();
            return;
        }
        node.say(Lang.t("Chọn một thiết bị đã lưu trước (gửi lần đầu bằng PIN để lưu)"));
    }

    /** Luôn hỏi lại trước khi gửi. */
    private void confirmSend() {
        List<Uri> uris = new ArrayList<>(pending);
        List<Node.Outgoing> items = new ArrayList<>();
        long bytes = 0;
        for (Uri uri : uris) {
            Node.Outgoing item = new Node.Outgoing();
            item.uri = uri;
            items.add(item);
        }
        if (uris.isEmpty()) {
            for (Gallery.Item media : gallery.selection()) {
                Node.Outgoing item = new Node.Outgoing();
                item.uri = media.uri();
                item.sentKey = media.key();
                items.add(item);
                bytes += media.size;
            }
        }
        if (items.isEmpty()) return;
        String target = host.getText().toString().trim();
        if (target.isEmpty()) {
            node.say(Lang.t("Chọn thiết bị đã lưu, hoặc nhập IP và PIN của máy nhận"));
            return;
        }
        String total = bytes > 0 ? " (" + android.text.format.Formatter.formatFileSize(this, bytes) + ")" : "";
        new AlertDialog.Builder(this)
                .setTitle(Lang.t("Gửi ") + items.size() + Lang.t(" file") + total + "?")
                .setMessage(Lang.t("Máy nhận: ") + target)
                .setPositiveButton(Lang.t("Gửi"), (d, w) -> send(items, () -> {
                    // Chỉ bỏ chọn khi đã gửi xong; lỗi thì giữ để bấm Gửi lại
                    pending.removeAll(uris);
                    gallery.clearSelection();
                    updateSend();
                }))
                .setNegativeButton(Lang.t("Huỷ"), (d, w) -> {
                    pending.clear();
                    updateSend();
                })
                .show();
    }

    // ----- Vòng đời và file được chia sẻ -----

    @Override
    protected void onResume() {
        super.onResume();
        node.start(); // có thể đã bị tắt từ thông báo
        node.setListener(this);
        List<String> addresses = new ArrayList<>();
        for (InterfaceAddress a : Node.localAddresses()) addresses.add(a.getAddress().getHostAddress());
        info.setText(Lang.t("MÁY NÀY  •  ") + String.join(" / ", addresses));
        node.tick();
        changed();
        loadGallery();
    }

    @Override
    protected void onPause() {
        node.setListener(null);
        super.onPause();
    }

    @Override
    protected void onDestroy() {
        // Không chạy nền thì đóng app là ngừng nhận
        if (isFinishing() && !node.background()) node.stop();
        gallery.close();
        super.onDestroy();
    }

    @Override
    public void onConfigurationChanged(Configuration config) {
        super.onConfigurationChanged(config);
        // Hệ thống chuyển sáng/tối trong lúc app đang mở
        int night = getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK;
        if (prefs.getInt("theme", 0) == 0 && night != shownNight) recreate();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        takeShared(intent);
    }

    /** File hoặc đường link được chia sẻ từ app khác (menu Chia sẻ). */
    private void takeShared(Intent intent) {
        if (takePairing(intent)) return;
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
        if (uris.isEmpty()) {
            CharSequence text = intent.getCharSequenceExtra(Intent.EXTRA_TEXT);
            if (text != null) composeText(text.toString());
            return;
        }
        pending.clear();
        pending.addAll(uris);
        updateSend();
        confirmSend();
    }

    @Override
    protected void onActivityResult(int request, int result, Intent data) {
        if (request == 3 && result == RESULT_OK && data != null) {
            // http://IP:45456/#p=PIN&w=MÃ_WEB (app chỉ cần PIN)
            Uri link = Uri.parse(data.getStringExtra("text"));
            String fragment = link.getFragment();
            confirmPairing(link.getHost(), fragment != null && fragment.startsWith("p=") ? fragment.substring(2).split("&", 2)[0] : null);
            return;
        }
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

    // ----- Quyền và thư viện -----

    private boolean granted(String permission) {
        return checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED;
    }

    private boolean notifyAllowed() {
        return Build.VERSION.SDK_INT < 33 || granted(Manifest.permission.POST_NOTIFICATIONS);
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

    /** Xin quyền xem ảnh/video và quyền hiện thông báo. */
    private void requestAccess() {
        List<String> wanted = new ArrayList<>();
        if (access() != FULL) {
            if (Build.VERSION.SDK_INT >= 33) {
                wanted.add(Manifest.permission.READ_MEDIA_IMAGES);
                wanted.add(Manifest.permission.READ_MEDIA_VIDEO);
                if (Build.VERSION.SDK_INT >= 34) wanted.add(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED);
            } else wanted.add(Manifest.permission.READ_EXTERNAL_STORAGE);
            // Đã bị từ chối hẳn thì Android không hỏi nữa, phải bật trong Cài đặt
            if (prefs.getBoolean("asked", false) && !shouldShowRequestPermissionRationale(wanted.get(0))) {
                startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                        Uri.fromParts("package", getPackageName(), null)));
                return;
            }
        }
        if (!notifyAllowed()) wanted.add(Manifest.permission.POST_NOTIFICATIONS);
        if (!wanted.isEmpty()) requestPermissions(wanted.toArray(new String[0]), 2);
    }

    @Override
    public void onRequestPermissionsResult(int request, String[] permissions, int[] results) {
        if (results.length > 0) prefs.edit().putBoolean("asked", true).putBoolean("askedNotify", true).apply();
        // Được phép thông báo thì dựng lại thông báo thường trực
        if (node.background()) startForegroundService(new Intent(this, ReceiveService.class));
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
                node.say(Lang.t("Lỗi đọc thư viện: ") + e.getMessage());
            }
        }).start();
    }

    private void showGallery(List<Gallery.Item> items, int access) {
        gallery.setItems(items);
        empty.setVisibility(items.isEmpty() ? View.VISIBLE : View.GONE);
        emptyText.setText(access == NONE
                ? Lang.t("Cho phép LanShare xem ảnh và video để hiện thư viện tại đây.\nKhông có gì được gửi khi bạn chưa bấm Gửi.")
                : Lang.t("Chưa có ảnh hay video nào"));
        emptyButton.setVisibility(access == FULL ? View.GONE : View.VISIBLE);
        if (access == PARTIAL && !items.isEmpty() && !node.busy())
            status.setText(Lang.t("Đang chỉ thấy một phần thư viện. Cấp quyền đầy đủ trong Cài đặt > Ứng dụng > LanShare."));
        updateSend();
    }
}
