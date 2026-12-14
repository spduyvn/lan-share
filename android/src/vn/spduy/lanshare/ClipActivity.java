package vn.spduy.lanshare;

import android.app.Activity;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Intent;
import android.widget.Toast;

import java.util.Collections;

/** Màn hình trong suốt của ô "Gửi clipboard": Android chỉ cho đọc clipboard khi app đang ở trước mặt. */
public class ClipActivity extends Activity {
    private boolean started;

    @Override
    public void onWindowFocusChanged(boolean focused) {
        super.onWindowFocusChanged(focused);
        if (!focused || started) return;
        started = true;
        Node node = Node.get(this);
        String target = node.prefs.getString("host", "");
        if (target.isEmpty()) {
            startActivity(new Intent(this, MainActivity.class));
            finishWith(Lang.t("Chọn máy nhận ở cửa sổ chính trước"));
            return;
        }
        ClipData clip = getSystemService(ClipboardManager.class).getPrimaryClip();
        CharSequence text = clip != null && clip.getItemCount() > 0 ? clip.getItemAt(0).getText() : null;
        if (text == null || text.length() == 0) finishWith(Lang.t("Clipboard đang trống"));
        else if (text.length() > Proto.MAX_TEXT / 3) finishWith(Lang.t("Văn bản quá dài"));
        else {
            Node.Outgoing item = new Node.Outgoing();
            item.text = text.toString();
            node.send(target, 0, Collections.singletonList(item), () -> {
            }, this::finishWith);
        }
    }

    private void finishWith(String message) {
        Toast.makeText(getApplicationContext(), message, Toast.LENGTH_LONG).show();
        finish();
    }
}
