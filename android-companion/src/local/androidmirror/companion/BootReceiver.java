package local.androidmirror.companion;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/** 开机或 App 更新后启动常驻服务（开机时无线调试默认是关的，由服务在常用 Wi-Fi 上重新打开）。 */
public final class BootReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        KeeperService.start(context);
    }
}
