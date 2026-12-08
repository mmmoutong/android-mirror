package local.androidmirror.companion;

import android.Manifest;
import android.content.ContentResolver;
import android.content.Context;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.net.ConnectivityManager;
import android.net.LinkAddress;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.RouteInfo;
import android.provider.Settings;
import android.util.Log;

import java.net.Inet4Address;
import java.util.HashSet;
import java.util.Set;

/**
 * 「无线调试」开关（Settings.Global adb_wifi_enabled）的读写。
 *
 * 只在「以前开过无线调试的 Wi-Fi」上自动重开：在系统没信任的网络上打开会弹确认框，
 * 不能在公共 Wi-Fi 上反复打扰。网络用「网关 + 网段」识别（读 SSID 需要定位权限，这里不要）。
 */
final class AdbWifi {
    private static final String TAG = "MirrorAdbWifi";
    static final String SETTING = "adb_wifi_enabled";
    private static final String PREFS = "adb_wifi";
    private static final String KEY_TRUSTED = "trusted_networks";
    static final String KEY_AUTO = "auto_keep";

    private AdbWifi() {
    }

    static SharedPreferences prefs(Context c) {
        return c.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
    }

    static boolean canWrite(Context c) {
        return c.checkSelfPermission(Manifest.permission.WRITE_SECURE_SETTINGS) == PackageManager.PERMISSION_GRANTED;
    }

    static boolean isAutoKeep(Context c) {
        return prefs(c).getBoolean(KEY_AUTO, true);
    }

    static boolean isEnabled(Context c) {
        return Settings.Global.getInt(c.getContentResolver(), SETTING, 0) == 1;
    }

    /** 当前 Wi-Fi 网络的识别串，如 "192.168.10.1|192.168.10.0/24"；不在 Wi-Fi 上返回 null。 */
    static String currentNetworkKey(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        // 优先当前默认网络；再找其他带默认网关的 Wi-Fi（跳过 Wi-Fi 直连/热点等内部网络）
        java.util.List<Network> candidates = new java.util.ArrayList<>();
        if (cm.getActiveNetwork() != null) candidates.add(cm.getActiveNetwork());
        for (Network n : cm.getAllNetworks()) if (!candidates.contains(n)) candidates.add(n);
        for (Network n : candidates) {
            NetworkCapabilities caps = cm.getNetworkCapabilities(n);
            if (caps == null || !caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) continue;
            if (!caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)) continue;
            LinkProperties lp = cm.getLinkProperties(n);
            if (lp == null) continue;
            String gateway = null;
            for (RouteInfo r : lp.getRoutes()) {
                if (r.isDefaultRoute() && r.getGateway() instanceof Inet4Address) {
                    gateway = r.getGateway().getHostAddress();
                }
            }
            String subnet = null;
            for (LinkAddress a : lp.getLinkAddresses()) {
                if (a.getAddress() instanceof Inet4Address) {
                    subnet = a.getAddress().getHostAddress().replaceAll("\\.\\d+$", ".0") + "/" + a.getPrefixLength();
                }
            }
            if (gateway != null && subnet != null) return gateway + "|" + subnet;
        }
        return null;
    }

    /** 当前 Wi-Fi 上本机的 IPv4 地址（状态页显示用）；不在 Wi-Fi 上返回 null。 */
    static String currentWifiAddress(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        Network active = cm.getActiveNetwork();
        java.util.List<Network> candidates = new java.util.ArrayList<>();
        if (active != null) candidates.add(active);
        for (Network n : cm.getAllNetworks()) if (!candidates.contains(n)) candidates.add(n);
        for (Network n : candidates) {
            NetworkCapabilities caps = cm.getNetworkCapabilities(n);
            if (caps == null || !caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) continue;
            if (!caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)) continue;
            LinkProperties lp = cm.getLinkProperties(n);
            if (lp == null) continue;
            for (LinkAddress a : lp.getLinkAddresses()) {
                if (a.getAddress() instanceof Inet4Address) return a.getAddress().getHostAddress();
            }
        }
        return null;
    }

    /** 无线调试已开时，记住当前网络为「可自动重开」。 */
    static void rememberCurrentNetworkIfEnabled(Context c) {
        if (!isEnabled(c)) return;
        String key = currentNetworkKey(c);
        if (key == null) return;
        Set<String> set = new HashSet<>(prefs(c).getStringSet(KEY_TRUSTED, new HashSet<>()));
        if (set.add(key)) {
            prefs(c).edit().putStringSet(KEY_TRUSTED, set).apply();
            Log.i(TAG, "remember network " + key);
        }
    }

    static boolean isCurrentNetworkTrusted(Context c) {
        String key = currentNetworkKey(c);
        return key != null && prefs(c).getStringSet(KEY_TRUSTED, new HashSet<>()).contains(key);
    }

    /** 需要时打开无线调试。返回是否做了操作。 */
    static boolean ensureEnabled(Context c) {
        if (!isAutoKeep(c) || !canWrite(c) || isEnabled(c)) return false;
        if (!isCurrentNetworkTrusted(c)) return false;
        try {
            ContentResolver cr = c.getContentResolver();
            Settings.Global.putInt(cr, SETTING, 1);
            Log.i(TAG, "wireless debugging re-enabled");
            return true;
        } catch (SecurityException e) {
            Log.w(TAG, "no WRITE_SECURE_SETTINGS", e);
            return false;
        }
    }
}
