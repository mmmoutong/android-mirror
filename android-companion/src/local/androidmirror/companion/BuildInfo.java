package local.androidmirror.companion;

/** 版本号：build.sh 从这里读取并写进 APK；Mac 端据此判断是否需要更新安装。 */
public final class BuildInfo {
    public static final int VERSION_CODE = 4;
    public static final String VERSION_NAME = "0.4";

    private BuildInfo() {
    }
}
