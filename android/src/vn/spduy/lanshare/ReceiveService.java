package vn.spduy.lanshare;

import android.app.PendingIntent;
import android.app.Service;
import android.app.NotificationManager;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.os.IBinder;

/** Giữ app sống để vẫn nhận được file khi không mở màn hình. */
public class ReceiveService extends Service {
    private static final int ID = 1;
    private static final String STOP = "stop";
    private long shown;

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        Node node = Node.get(this);
        PendingIntent stop = PendingIntent.getService(this, 1,
                new Intent(this, ReceiveService.class).setAction(STOP), PendingIntent.FLAG_IMMUTABLE);
        startForeground(ID, node.statusNotification(stop), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE);
        if (intent != null && STOP.equals(intent.getAction())) {
            node.prefs.edit().putBoolean("background", false).apply();
            if (!node.visible()) node.stop(); // đang mở màn hình thì vẫn nhận
            node.notifyChanged();
            stopForeground(STOP_FOREGROUND_REMOVE);
            stopSelf();
            return START_NOT_STICKY;
        }
        node.start();
        String action = intent == null ? null : intent.getAction();
        if ("yes".equals(action) || "no".equals(action)) node.answered(intent.getIntExtra("id", 0), "yes".equals(action));
        node.serviceUpdate = () -> {
            // Android giới hạn tốc độ cập nhật thông báo
            long now = System.currentTimeMillis();
            if (node.busy() && now - shown < 1000) return;
            shown = now;
            getSystemService(NotificationManager.class).notify(ID, node.statusNotification(stop));
        };
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        Node.get(this).serviceUpdate = null;
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
