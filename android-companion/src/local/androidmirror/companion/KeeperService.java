package local.androidmirror.companion;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.database.ContentObserver;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.wifi.WifiManager;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.PowerManager;
import android.provider.Settings;
import android.util.Log;

/**
 * 常驻前台服务：
 * 1. 无线调试被关掉（锁屏断网、重连 Wi-Fi、开机）后，在常用 Wi-Fi 上自动重新打开；
 * 2. 维持与 Mac 的连接（通知转发、镜像状态）；
 * 3. Mac 正在镜像时持有 WakeLock / WifiLock，避免手机锁屏后 Wi-Fi 休眠导致断流。
 */
public final class KeeperService extends Service implements MacLink.Listener {
    private static final String TAG = "MirrorKeeper";
    private static final String CHANNEL = "keeper";
    private static final int NOTIFICATION_ID = 1;
    private static final long CHECK_INTERVAL_MS = 20_000;

    private final Handler handler = new Handler(Looper.getMainLooper());
    private ConnectivityManager.NetworkCallback wifiCallback;
    private ContentObserver adbObserver;
    private PowerManager.WakeLock wakeLock;
    private WifiManager.WifiLock wifiLock;

    static void start(Context c) {
        try {
            c.startForegroundService(new Intent(c, KeeperService.class));
        } catch (Exception e) {
            Log.w(TAG, "cannot start service", e);
        }
    }

    private final Runnable periodicCheck = new Runnable() {
        @Override
        public void run() {
            check();
            handler.postDelayed(this, CHECK_INTERVAL_MS);
        }
    };

    @Override
    public void onCreate() {
        super.onCreate();
        startForeground(NOTIFICATION_ID, buildNotification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE);

        MacLink link = MacLink.get();
        link.setListener(this);
        link.start();

        ConnectivityManager cm = getSystemService(ConnectivityManager.class);
        wifiCallback = new ConnectivityManager.NetworkCallback() {
            @Override
            public void onAvailable(Network network) {
                // 连上 Wi-Fi 后稍等网络稳定再开
                handler.postDelayed(KeeperService.this::check, 3000);
            }
        };
        cm.registerNetworkCallback(new NetworkRequest.Builder()
                .addTransportType(NetworkCapabilities.TRANSPORT_WIFI).build(), wifiCallback);

        adbObserver = new ContentObserver(handler) {
            @Override
            public void onChange(boolean selfChange) {
                if (AdbWifi.isEnabled(KeeperService.this)) {
                    AdbWifi.rememberCurrentNetworkIfEnabled(KeeperService.this);
                } else {
                    // 被系统关掉：过几秒再打开（给用户手动关的余地见设置里的开关）
                    handler.postDelayed(KeeperService.this::check, 5000);
                }
                updateNotification();
            }
        };
        getContentResolver().registerContentObserver(Settings.Global.getUriFor(AdbWifi.SETTING), false, adbObserver);

        handler.post(periodicCheck);
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        check();
        return START_STICKY;
    }

    private void check() {
        AdbWifi.rememberCurrentNetworkIfEnabled(this);
        AdbWifi.ensureEnabled(this);
        updateNotification();
    }

    // MacLink.Listener（在 mac-link 线程回调）

    @Override
    public void onConnectionChanged(boolean connected) {
        handler.post(this::updateNotification);
    }

    @Override
    public void onMirroringChanged(boolean active) {
        handler.post(() -> {
            if (active) acquireLocks();
            else releaseLocks();
            updateNotification();
        });
    }

    @SuppressWarnings("deprecation")
    private void acquireLocks() {
        if (wakeLock == null) {
            PowerManager pm = getSystemService(PowerManager.class);
            wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "AndroidMirror:mirroring");
            wakeLock.setReferenceCounted(false);
        }
        if (wifiLock == null) {
            WifiManager wm = getSystemService(WifiManager.class);
            wifiLock = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "AndroidMirror:mirroring");
            wifiLock.setReferenceCounted(false);
        }
        wakeLock.acquire(6 * 60 * 60 * 1000L); // 最长 6 小时兜底，防止忘记释放
        wifiLock.acquire();
        Log.i(TAG, "locks acquired");
    }

    private void releaseLocks() {
        if (wakeLock != null && wakeLock.isHeld()) wakeLock.release();
        if (wifiLock != null && wifiLock.isHeld()) wifiLock.release();
        Log.i(TAG, "locks released");
    }

    // 前台通知

    private Notification buildNotification() {
        NotificationManager nm = getSystemService(NotificationManager.class);
        if (nm.getNotificationChannel(CHANNEL) == null) {
            NotificationChannel ch = new NotificationChannel(CHANNEL, "与 Mac 的连接", NotificationManager.IMPORTANCE_MIN);
            ch.setShowBadge(false);
            nm.createNotificationChannel(ch);
        }
        MacLink link = MacLink.get();
        String text;
        if (link.isMirroring()) text = "Mac 正在镜像";
        else if (link.isConnected()) text = "已连接 Mac";
        else if (AdbWifi.isEnabled(this)) text = "无线调试已开启，等待 Mac 连接";
        else text = "无线调试未开启";

        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class),
                PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Builder(this, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_mirror)
                .setContentTitle(getString(R.string.app_name))
                .setContentText(text)
                .setContentIntent(open)
                .setOngoing(true)
                .build();
    }

    private void updateNotification() {
        getSystemService(NotificationManager.class).notify(NOTIFICATION_ID, buildNotification());
    }

    @Override
    public void onDestroy() {
        handler.removeCallbacksAndMessages(null);
        if (wifiCallback != null) getSystemService(ConnectivityManager.class).unregisterNetworkCallback(wifiCallback);
        if (adbObserver != null) getContentResolver().unregisterContentObserver(adbObserver);
        MacLink.get().setListener(null);
        releaseLocks();
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
