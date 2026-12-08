package local.androidmirror.companion;

import android.util.Log;

import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.CopyOnWriteArrayList;

/**
 * 与 Mac 的连接。Mac 端执行 `adb reverse tcp:27200 tcp:27200`，
 * 手机连本机 127.0.0.1:27200 即经由已认证的 adb 通道到达 Mac，无需另做配对。
 * 协议：每行一个 JSON。
 *   手机 → Mac：{"type":"hello"}、{"type":"notification",...}、{"type":"notificationRemoved","key":...}
 *   Mac → 手机：{"type":"mirroring","active":true|false}
 */
public final class MacLink {
    private static final String TAG = "MirrorLink";
    static final int PORT = 27200;

    public interface Listener {
        void onConnectionChanged(boolean connected);
        void onMirroringChanged(boolean active);
    }

    private static MacLink instance;

    public static synchronized MacLink get() {
        if (instance == null) instance = new MacLink();
        return instance;
    }

    private Thread thread;
    private volatile Socket socket;
    private volatile OutputStream out;
    private volatile Listener listener;
    private volatile boolean mirroring;
    /** 额外的观察者（如状态页），与 KeeperService 使用的单个 listener 并存。回调在 mac-link 线程。 */
    private final CopyOnWriteArrayList<Listener> observers = new CopyOnWriteArrayList<>();

    public boolean isConnected() {
        return out != null;
    }

    public boolean isMirroring() {
        return mirroring;
    }

    public void setListener(Listener l) {
        listener = l;
    }

    public void addObserver(Listener l) {
        observers.addIfAbsent(l);
    }

    public void removeObserver(Listener l) {
        observers.remove(l);
    }

    public synchronized void start() {
        if (thread != null) return;
        thread = new Thread(this::loop, "mac-link");
        thread.setDaemon(true);
        thread.start();
    }

    /** 发送一条消息；未连接时直接丢弃（不补发旧通知）。 */
    public void send(JSONObject msg) {
        OutputStream o = out;
        if (o == null) return;
        byte[] line = (msg.toString() + "\n").getBytes(StandardCharsets.UTF_8);
        synchronized (this) {
            try {
                o.write(line);
                o.flush();
            } catch (Exception e) {
                closeQuietly();
            }
        }
    }

    private void loop() {
        while (true) {
            try (Socket s = new Socket()) {
                s.connect(new InetSocketAddress("127.0.0.1", PORT), 2000);
                s.setTcpNoDelay(true);
                socket = s;
                out = s.getOutputStream();
                Log.i(TAG, "connected to Mac");
                notifyConnection(true);
                send(new JSONObject().put("type", "hello").put("version", BuildInfo.VERSION_CODE));

                BufferedReader in = new BufferedReader(new InputStreamReader(s.getInputStream(), StandardCharsets.UTF_8));
                String line;
                while ((line = in.readLine()) != null) {
                    handle(line);
                }
            } catch (Exception e) {
                // Mac 端没开或隧道还没建：稍后重试
            } finally {
                boolean wasConnected = out != null;
                closeQuietly();
                if (wasConnected) {
                    Log.i(TAG, "disconnected from Mac");
                    notifyConnection(false);
                    setMirroring(false);
                }
            }
            try {
                Thread.sleep(3000);
            } catch (InterruptedException ignored) {
                return;
            }
        }
    }

    private void handle(String line) {
        try {
            JSONObject msg = new JSONObject(line);
            if ("mirroring".equals(msg.optString("type"))) {
                setMirroring(msg.optBoolean("active"));
            }
        } catch (Exception e) {
            Log.w(TAG, "bad message: " + line);
        }
    }

    private void setMirroring(boolean active) {
        if (mirroring == active) return;
        mirroring = active;
        Listener l = listener;
        if (l != null) l.onMirroringChanged(active);
        for (Listener o : observers) o.onMirroringChanged(active);
    }

    private void notifyConnection(boolean connected) {
        Listener l = listener;
        if (l != null) l.onConnectionChanged(connected);
        for (Listener o : observers) o.onConnectionChanged(connected);
    }

    private void closeQuietly() {
        out = null;
        Socket s = socket;
        socket = null;
        if (s != null) {
            try {
                s.close();
            } catch (Exception ignored) {
            }
        }
    }
}
