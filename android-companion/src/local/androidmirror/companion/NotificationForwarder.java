package local.androidmirror.companion;

import android.app.Notification;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageManager;
import android.os.Bundle;
import android.service.notification.NotificationListenerService;
import android.service.notification.StatusBarNotification;

import org.json.JSONObject;

import java.util.HashMap;
import java.util.Map;

/** 把手机通知转发到 Mac（Mac 端只显示提醒）。 */
public final class NotificationForwarder extends NotificationListenerService {
    private final Map<String, String> lastSent = new HashMap<>();
    private final Map<String, String> labels = new HashMap<>();

    @Override
    public void onListenerConnected() {
        MacLink.get().start();
        KeeperService.start(this);
    }

    @Override
    public void onNotificationPosted(StatusBarNotification sbn) {
        if (getPackageName().equals(sbn.getPackageName())) return;
        Notification n = sbn.getNotification();
        if (sbn.isOngoing() || (n.flags & Notification.FLAG_GROUP_SUMMARY) != 0) return;
        if ((n.flags & Notification.FLAG_FOREGROUND_SERVICE) != 0) return;

        Bundle extras = n.extras;
        String title = str(extras.getCharSequence(Notification.EXTRA_TITLE));
        CharSequence big = extras.getCharSequence(Notification.EXTRA_BIG_TEXT);
        String text = str(big != null ? big : extras.getCharSequence(Notification.EXTRA_TEXT));
        if (title.isEmpty() && text.isEmpty()) return;

        // 同一条通知内容没变（例如进度刷新）时不重复发
        String key = sbn.getKey();
        String fingerprint = title + "\u0000" + text;
        if (fingerprint.equals(lastSent.get(key))) return;
        lastSent.put(key, fingerprint);
        if (lastSent.size() > 200) lastSent.clear();

        try {
            MacLink.get().send(new JSONObject()
                    .put("type", "notification")
                    .put("key", key)
                    .put("pkg", sbn.getPackageName())
                    .put("app", appLabel(sbn.getPackageName()))
                    .put("title", title)
                    .put("text", text)
                    .put("when", sbn.getPostTime()));
        } catch (Exception ignored) {
        }
    }

    @Override
    public void onNotificationRemoved(StatusBarNotification sbn) {
        lastSent.remove(sbn.getKey());
        try {
            MacLink.get().send(new JSONObject().put("type", "notificationRemoved").put("key", sbn.getKey()));
        } catch (Exception ignored) {
        }
    }

    private String appLabel(String pkg) {
        String cached = labels.get(pkg);
        if (cached != null) return cached;
        String label = pkg;
        try {
            PackageManager pm = getPackageManager();
            ApplicationInfo info = pm.getApplicationInfo(pkg, 0);
            label = pm.getApplicationLabel(info).toString();
        } catch (Exception ignored) {
        }
        labels.put(pkg, label);
        return label;
    }

    private static String str(CharSequence cs) {
        return cs == null ? "" : cs.toString().trim();
    }
}
