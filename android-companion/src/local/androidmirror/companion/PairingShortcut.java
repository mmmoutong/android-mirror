package local.androidmirror.companion;

import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ActivityInfo;
import android.content.pm.PackageManager;
import android.content.pm.ResolveInfo;
import android.os.Bundle;
import android.provider.Settings;
import android.util.Log;
import android.widget.Toast;

/**
 * 跳到「无线调试 → 使用二维码配对设备」。
 * 系统没有公开的跳转入口，按以下顺序尝试，找到第一个系统允许打开的页面：
 *   1. 扫码配对页（AdbQrCodeActivity，部分系统对外开放）
 *   2. 无线调试页（Settings$WirelessDebuggingActivity）
 *   3. 开发者选项，并高亮「无线调试」这一项
 */
final class PairingShortcut {
    private static final String TAG = "MirrorPairing";
    private static final String SETTINGS = "com.android.settings";

    private PairingShortcut() {
    }

    static void open(Context c) {
        if (tryComponent(c, SETTINGS + ".development.AdbQrCodeActivity")) return;
        if (tryComponent(c, SETTINGS + ".Settings$WirelessDebuggingActivity")) return;
        if (openDeveloperOptions(c)) {
            Toast.makeText(c, "点「无线调试」进入，再点「使用二维码配对设备」", Toast.LENGTH_LONG).show();
        }
    }

    /** 打开「无线调试」页面（打不开时退到开发者选项并高亮该项），不提示扫码。 */
    static void openWirelessDebugging(Context c) {
        if (tryComponent(c, SETTINGS + ".Settings$WirelessDebuggingActivity")) return;
        if (openDeveloperOptions(c)) {
            Toast.makeText(c, "点「无线调试」进入", Toast.LENGTH_SHORT).show();
        }
    }

    private static boolean tryComponent(Context c, String cls) {
        Intent i = new Intent().setComponent(new ComponentName(SETTINGS, cls))
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        if (isLaunchable(c, i) && tryStart(c, i)) {
            Log.i(TAG, "opened " + cls);
            return true;
        }
        return false;
    }

    /** 开发者选项，并高亮「无线调试」这一项。 */
    private static boolean openDeveloperOptions(Context c) {
        Intent dev = new Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        Bundle args = new Bundle();
        args.putString(":settings:fragment_args_key", "toggle_adb_wireless");
        dev.putExtra(":settings:fragment_args_key", "toggle_adb_wireless");
        dev.putExtra(":settings:show_fragment_args", args);
        return tryStart(c, dev);
    }

    private static boolean isLaunchable(Context c, Intent i) {
        ResolveInfo ri = c.getPackageManager().resolveActivity(i, PackageManager.MATCH_DEFAULT_ONLY);
        if (ri == null) {
            ri = c.getPackageManager().resolveActivity(i, 0);
        }
        if (ri == null) return false;
        ActivityInfo ai = ri.activityInfo;
        return ai != null && ai.exported && (ai.permission == null
                || c.checkSelfPermission(ai.permission) == PackageManager.PERMISSION_GRANTED);
    }

    private static boolean tryStart(Context c, Intent i) {
        try {
            c.startActivity(i);
            return true;
        } catch (Exception e) {
            Log.w(TAG, "cannot open " + i, e);
            return false;
        }
    }
}
