package vn.spduy.lanshare;

import android.Manifest;
import android.app.Activity;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.hardware.Camera;
import android.os.Bundle;
import android.view.Gravity;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.WindowManager;
import android.widget.FrameLayout;
import android.widget.TextView;
import android.widget.Toast;

import java.io.IOException;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** Màn hình quét mã QR ghép đôi. Trả về nội dung mã trong extra "text". */
// android.hardware.Camera đã cũ nhưng vẫn chạy trên mọi bản Android và gọn hơn Camera2 rất nhiều
@SuppressWarnings("deprecation")
public class ScanActivity extends Activity implements SurfaceHolder.Callback {
    private final ExecutorService reader = Executors.newSingleThreadExecutor();
    private Camera camera;
    private SurfaceView preview;
    private SurfaceHolder ready;
    private TextView hint;
    private boolean done;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(0xFF000000);
        preview = new SurfaceView(this);
        preview.getHolder().addCallback(this);
        root.addView(preview, new FrameLayout.LayoutParams(-1, -1, Gravity.CENTER));
        hint = new TextView(this);
        hint.setText(Lang.t("Đưa mã QR trên laptop vào khung hình"));
        hint.setTextColor(0xFFFFFFFF);
        hint.setTextSize(16);
        hint.setGravity(Gravity.CENTER);
        hint.setBackgroundColor(0x99000000);
        int pad = (int) (20 * getResources().getDisplayMetrics().density);
        hint.setPadding(pad, pad, pad, pad);
        root.addView(hint, new FrameLayout.LayoutParams(-1, -2, Gravity.BOTTOM));
        root.setFitsSystemWindows(true);
        setContentView(root);
        if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(new String[]{Manifest.permission.CAMERA}, 1);
    }

    @Override
    public void onRequestPermissionsResult(int request, String[] permissions, int[] results) {
        if (results.length > 0 && results[0] == PackageManager.PERMISSION_GRANTED) open();
        else {
            Toast.makeText(this, Lang.t("Cần quyền máy ảnh để quét mã"), Toast.LENGTH_LONG).show();
            finish();
        }
    }

    @Override
    public void surfaceCreated(SurfaceHolder holder) {
        ready = holder;
        open();
    }

    @Override
    public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder holder) {
        ready = null;
        close();
    }

    @Override
    protected void onDestroy() {
        close();
        reader.shutdownNow();
        super.onDestroy();
    }

    private void open() {
        if (camera != null || ready == null
                || checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) return;
        try {
            camera = Camera.open();
            if (camera == null) throw new RuntimeException(Lang.t("không có máy ảnh sau"));
            Camera.Parameters parameters = camera.getParameters();
            Camera.Size best = null;
            for (Camera.Size size : parameters.getSupportedPreviewSizes())
                if (best == null || Math.abs(size.width * size.height - 1280 * 720)
                        < Math.abs(best.width * best.height - 1280 * 720)) best = size;
            parameters.setPreviewSize(best.width, best.height);
            if (parameters.getSupportedFocusModes().contains(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE))
                parameters.setFocusMode(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE);
            camera.setParameters(parameters);
            camera.setDisplayOrientation(90);
            // Ảnh xoay dọc: giữ đúng tỉ lệ để hình không bị méo
            int width = ((FrameLayout) preview.getParent()).getWidth();
            FrameLayout.LayoutParams box = new FrameLayout.LayoutParams(width, width * best.width / best.height,
                    Gravity.CENTER);
            preview.setLayoutParams(box);
            camera.setPreviewDisplay(ready);
            int frameWidth = best.width, frameHeight = best.height;
            camera.addCallbackBuffer(new byte[frameWidth * frameHeight * 3 / 2]);
            camera.setPreviewCallbackWithBuffer((frame, source) -> scan(frame, frameWidth, frameHeight));
            camera.startPreview();
        } catch (IOException | RuntimeException e) {
            Toast.makeText(this, Lang.t("Không mở được máy ảnh: ") + e.getMessage(), Toast.LENGTH_LONG).show();
            finish();
        }
    }

    /** Đọc ở luồng nền; đọc xong mới xin khung hình tiếp theo. */
    private void scan(byte[] frame, int width, int height) {
        if (done || reader.isShutdown()) return;
        reader.execute(() -> {
            // Phần đầu của khung NV21 chính là ảnh xám
            String text = QrReader.decode(frame, width, height);
            runOnUiThread(() -> {
                if (done || camera == null) return;
                if (text != null && text.startsWith("http://") && text.contains(":45456/#p=")) {
                    done = true;
                    setResult(RESULT_OK, new Intent().putExtra("text", text));
                    finish();
                    return;
                }
                if (text != null) hint.setText(Lang.t("Đây không phải mã ghép đôi của LanShare"));
                camera.addCallbackBuffer(frame);
            });
        });
    }

    private void close() {
        if (camera == null) return;
        camera.setPreviewCallbackWithBuffer(null);
        camera.stopPreview();
        camera.release();
        camera = null;
    }
}
