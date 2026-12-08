package local.androidmirror.companion;

import android.Manifest;
import android.app.Activity;
import android.app.NotificationManager;
import android.content.ComponentName;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.database.ContentObserver;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.provider.Settings;
import android.view.View;
import android.view.WindowInsets;
import android.widget.ImageView;
import android.widget.Switch;
import android.widget.TextView;

/**
 * 状态页（Material 3）：显示与 Mac 的连接状态和各项权限是否就绪。
 * 正常情况下由 Mac 端自动授权，不需要手动操作；某一项没就绪时点按该行可跳到对应的系统设置。
 */
public final class MainActivity extends Activity {
    private final Handler handler = new Handler(Looper.getMainLooper());

    private View hero;
    private View heroIconBg;
    private ImageView heroIcon;
    private TextView heroTitle;
    private TextView heroSummary;
    private ImageView heroNetworkIcon;
    private TextView heroNetwork;
    private Row rowAdb;
    private Row rowPermission;
    private Row rowNotifications;
    private Row rowBattery;
    private Switch autoSwitch;

    /** Mac 连接/镜像状态变化时刷新（回调在 mac-link 线程，切回主线程）。 */
    private final MacLink.Listener linkObserver = new MacLink.Listener() {
        @Override
        public void onConnectionChanged(boolean connected) {
            handler.post(MainActivity.this::refresh);
        }

        @Override
        public void onMirroringChanged(boolean active) {
            handler.post(MainActivity.this::refresh);
        }
    };

    /** 「无线调试」开关变化时刷新。 */
    private final ContentObserver adbObserver = new ContentObserver(handler) {
        @Override
        public void onChange(boolean selfChange) {
            refresh();
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        KeeperService.start(this);
        if (checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, 1);
        }

        getWindow().setDecorFitsSystemWindows(false);
        setContentView(R.layout.activity_main);
        applyInsets();

        hero = findViewById(R.id.hero);
        heroIconBg = findViewById(R.id.hero_icon_bg);
        heroIcon = findViewById(R.id.hero_icon);
        heroTitle = findViewById(R.id.hero_title);
        heroSummary = findViewById(R.id.hero_summary);
        heroNetworkIcon = findViewById(R.id.hero_network_icon);
        heroNetwork = findViewById(R.id.hero_network);
        for (int id : new int[]{R.id.hero, R.id.checks_card, R.id.settings_card}) {
            findViewById(id).setClipToOutline(true); // 让行的点按波纹不超出圆角
        }

        rowAdb = new Row(findViewById(R.id.row_adb), R.drawable.ic_wifi, "无线调试");
        rowPermission = new Row(findViewById(R.id.row_permission), R.drawable.ic_key, "自动重开权限");
        rowNotifications = new Row(findViewById(R.id.row_notifications), R.drawable.ic_notifications, "通知转发");
        rowBattery = new Row(findViewById(R.id.row_battery), R.drawable.ic_battery, "电池优化");

        rowAdb.view.setOnClickListener(v -> PairingShortcut.openWirelessDebugging(this));
        // WRITE_SECURE_SETTINGS 只能由 Mac 端通过 adb 授予，这里打开本应用的「应用信息」页
        rowPermission.view.setOnClickListener(v -> open(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                Uri.fromParts("package", getPackageName(), null))));
        rowNotifications.view.setOnClickListener(v -> {
            Intent detail = new Intent(Settings.ACTION_NOTIFICATION_LISTENER_DETAIL_SETTINGS)
                    .putExtra(Settings.EXTRA_NOTIFICATION_LISTENER_COMPONENT_NAME,
                            new ComponentName(this, NotificationForwarder.class).flattenToString());
            if (!open(detail)) open(new Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS));
        });
        rowBattery.view.setOnClickListener(v -> open(new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)));

        autoSwitch = findViewById(R.id.auto_switch);
        autoSwitch.setChecked(AdbWifi.isAutoKeep(this));
        autoSwitch.setOnCheckedChangeListener((b, on) -> {
            AdbWifi.prefs(this).edit().putBoolean(AdbWifi.KEY_AUTO, on).apply();
            KeeperService.start(this);
        });
        findViewById(R.id.auto_row).setOnClickListener(v -> autoSwitch.toggle());

        findViewById(R.id.pair_button).setOnClickListener(v -> PairingShortcut.open(this));
        ((TextView) findViewById(R.id.version)).setText("版本 " + BuildInfo.VERSION_NAME);
    }

    /** 边到边显示：内容避开状态栏、导航栏和挖孔。 */
    private void applyInsets() {
        View scroll = findViewById(R.id.scroll);
        int top = scroll.getPaddingTop();
        int bottom = scroll.getPaddingBottom();
        scroll.setOnApplyWindowInsetsListener((v, insets) -> {
            android.graphics.Insets bars = insets.getInsets(
                    WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
            v.setPadding(bars.left, top + bars.top, bars.right, bottom + bars.bottom);
            return WindowInsets.CONSUMED;
        });
    }

    @Override
    protected void onResume() {
        super.onResume();
        MacLink.get().addObserver(linkObserver);
        getContentResolver().registerContentObserver(Settings.Global.getUriFor(AdbWifi.SETTING), false, adbObserver);
        autoSwitch.setChecked(AdbWifi.isAutoKeep(this));
        refresh();
    }

    @Override
    protected void onPause() {
        MacLink.get().removeObserver(linkObserver);
        getContentResolver().unregisterContentObserver(adbObserver);
        handler.removeCallbacksAndMessages(null);
        super.onPause();
    }

    private void refresh() {
        boolean adbOn = AdbWifi.isEnabled(this);
        boolean trusted = AdbWifi.isCurrentNetworkTrusted(this);
        boolean canWrite = AdbWifi.canWrite(this);
        boolean listener = getSystemService(NotificationManager.class)
                .isNotificationListenerAccessGranted(new ComponentName(this, NotificationForwarder.class));
        boolean battery = getSystemService(PowerManager.class).isIgnoringBatteryOptimizations(getPackageName());
        MacLink link = MacLink.get();

        // 状态卡
        int bg, iconBg, iconFg, titleColor, bodyColor, icon;
        String title, summary;
        if (link.isMirroring()) {
            bg = color(R.color.md_primary_container);
            iconBg = color(R.color.md_primary);
            iconFg = color(R.color.md_on_primary);
            titleColor = bodyColor = color(R.color.md_on_primary_container);
            icon = R.drawable.ic_cast_connected;
            title = "正在镜像";
            summary = "Mac 正在显示和控制这台手机";
        } else if (link.isConnected()) {
            bg = color(R.color.md_primary_container);
            iconBg = color(R.color.md_primary);
            iconFg = color(R.color.md_on_primary);
            titleColor = bodyColor = color(R.color.md_on_primary_container);
            icon = R.drawable.ic_phonelink;
            title = "已连接 Mac";
            summary = "通知会转发到 Mac，可随时开始镜像";
        } else if (adbOn) {
            bg = color(R.color.md_surface_container_high);
            iconBg = color(R.color.md_secondary_container);
            iconFg = color(R.color.md_on_secondary_container);
            titleColor = color(R.color.md_on_surface);
            bodyColor = color(R.color.md_on_surface_variant);
            icon = R.drawable.ic_hourglass;
            title = "等待连接";
            summary = "无线调试已开启，在 Mac 上打开 Android Mirror 即可连接";
        } else {
            bg = color(R.color.md_error_container);
            iconBg = color(R.color.md_error);
            iconFg = color(R.color.md_on_error);
            titleColor = bodyColor = color(R.color.md_on_error_container);
            icon = R.drawable.ic_wifi_off;
            title = "无线调试未开启";
            summary = trusted && canWrite && AdbWifi.isAutoKeep(this)
                    ? "正在自动重新打开…" : "在开发者选项里打开「无线调试」，Mac 才能连接";
        }
        hero.setBackgroundTintList(ColorStateList.valueOf(bg));
        heroIconBg.setBackgroundTintList(ColorStateList.valueOf(iconBg));
        heroIcon.setImageResource(icon);
        heroIcon.setImageTintList(ColorStateList.valueOf(iconFg));
        heroTitle.setText(title);
        heroTitle.setTextColor(titleColor);
        heroSummary.setText(summary);
        heroSummary.setTextColor(bodyColor);

        String ip = AdbWifi.currentWifiAddress(this);
        heroNetworkIcon.setImageResource(ip != null ? R.drawable.ic_wifi : R.drawable.ic_wifi_off);
        heroNetworkIcon.setImageTintList(ColorStateList.valueOf(bodyColor));
        heroNetwork.setTextColor(bodyColor);
        heroNetwork.setText(ip == null ? "未连接 Wi-Fi"
                : "Wi-Fi · " + ip + (trusted ? " · 已记住此网络" : " · 未记住此网络"));

        // 检查项
        rowAdb.set(adbOn, adbOn ? "已开启" : "未开启",
                trusted ? "已记住当前 Wi-Fi，被关掉后会自动重开"
                        : ip == null ? "连接 Wi-Fi 后才能使用"
                        : "当前 Wi-Fi 未记住：在此网络上开一次即可");
        rowPermission.set(canWrite, canWrite ? "已授予" : "未授予",
                canWrite ? "可以自动重新打开无线调试" : "Mac 连接手机时会自动授予");
        rowNotifications.set(listener, listener ? "已开启" : "未开启",
                listener ? "手机通知会显示在 Mac 上" : "点按开启通知使用权");
        rowBattery.set(battery, battery ? "已豁免" : "未豁免",
                battery ? "锁屏后也能保持连接" : "锁屏后可能被系统停掉，点按设为不优化");
    }

    private boolean open(Intent intent) {
        try {
            startActivity(intent);
            return true;
        } catch (Exception e) {
            return false;
        }
    }

    private int color(int res) {
        return getColor(res);
    }

    /** 检查项的一行（布局见 item_check.xml）。 */
    private final class Row {
        final View view;
        private final TextView summary;
        private final View state;
        private final ImageView stateIcon;
        private final TextView stateText;
        private final String title;

        Row(View view, int icon, String title) {
            this.view = view;
            this.title = title;
            ((ImageView) view.findViewById(R.id.row_icon)).setImageResource(icon);
            ((TextView) view.findViewById(R.id.row_title)).setText(title);
            summary = view.findViewById(R.id.row_summary);
            state = view.findViewById(R.id.row_state);
            stateIcon = view.findViewById(R.id.row_state_icon);
            stateText = view.findViewById(R.id.row_state_text);
        }

        void set(boolean ok, String stateLabel, String supporting) {
            summary.setText(supporting);
            stateText.setText(stateLabel);
            stateIcon.setImageResource(ok ? R.drawable.ic_check_circle : R.drawable.ic_error);
            int fg = color(ok ? R.color.md_on_primary_container : R.color.md_on_error_container);
            int bg = color(ok ? R.color.md_primary_container : R.color.md_error_container);
            stateIcon.setImageTintList(ColorStateList.valueOf(fg));
            stateText.setTextColor(fg);
            state.setBackgroundTintList(ColorStateList.valueOf(bg));
            view.setContentDescription(title + "，" + stateLabel + "。" + supporting);
        }
    }
}
