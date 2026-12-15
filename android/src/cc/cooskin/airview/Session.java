package cc.cooskin.airview;

import android.content.Context;
import android.content.SharedPreferences;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import java.io.IOException;
import java.net.SocketTimeoutException;
import java.util.UUID;
import javax.net.ssl.SSLException;
import org.json.JSONObject;

/** Session transitions run on the main looper. Stale results cannot claim a newer grant. */
final class Session {
    enum Phase { CONNECTING, WAITING, APPROVED, REQUESTING, STARTING, SHARING }
    static Session current;
    static Runnable listener;
    static String message;
    private static final Handler main = new Handler(Looper.getMainLooper());
    final Channel channel = new Channel();
    final String id = UUID.randomUUID().toString();
    final boolean audio;
    private final Context app;
    Phase phase = Phase.CONNECTING;
    String detail;
    CastService service;
    volatile boolean stopped;

    private static SharedPreferences prefs(Context context) {
        return context.getSharedPreferences("lastComputer", Context.MODE_PRIVATE);
    }
    static Pairing last(Context context) {
        SharedPreferences saved = prefs(context);
        if (saved.getInt("port", 0) != Pairing.PORT) return null;
        try { return new Pairing(saved.getString("host", null), saved.getString("pin", null), saved.getString("token", null)); }
        catch (IllegalArgumentException e) { return null; }
    }
    static void forget(Context context) { prefs(context).edit().clear().apply(); }

    Session(Context context, Pairing pc, boolean reconnect, boolean audio) {
        app = context.getApplicationContext();
        this.audio = audio;
        current = this;
        message = null;
        update(Phase.CONNECTING, reconnect ? "正在局域网内查找上次的电脑。" : "正在核对电脑 " + pc.host + " 的身份。");
        new Thread(() -> connect(pc, reconnect), "AirView pair").start();
    }

    private void connect(Pairing saved, boolean reconnect) {
        try {
            Pairing pc = reconnect ? saved.discover() : saved;
            String next = reconnect ? saved.token : Pairing.newToken();
            String name = Pairing.deviceName(Build.MODEL);
            String hello = new JSONObject().put("v", 1).put("token", pc.token).put("name", name).put("next", next).toString();
            channel.connect(pc, hello);
            post(() -> update(Phase.WAITING, "请在电脑 " + pc.host + " 上允许这台手机连接。"));
            String response = channel.approval();
            switch (response) {
                case "OK": break;
                case "DENIED": fail("电脑拒绝了连接，请在电脑上确认设备后再试。"); return;
                case "BUSY": fail("电脑当前正在投屏，结束后再试。"); return;
                default: fail("配对已失效，请重新扫描电脑上的配对码。"); return;
            }
            post(() -> {
                prefs(app).edit().putString("host", pc.host).putInt("port", Pairing.PORT)
                    .putString("pin", pc.pin).putString("token", next).apply();
                main.postDelayed(() -> {
                    if (current == this && phase != Phase.SHARING) end("等待共享超时，请重新连接。");
                }, 68_000);
                update(Phase.APPROVED, "电脑已允许连接。确认共享范围后才能投屏。");
            });
            channel.awaitEnd();
            fail("电脑已断开连接。");
        } catch (SocketTimeoutException e) { fail("连接超时，请检查电脑端是否正在等待连接。"); }
        catch (SSLException e) { fail("无法核对电脑身份，请重新扫描你信任的电脑上的配对码。"); }
        catch (Exception e) { fail("连接已中断，请确认手机与电脑连接同一路由器，然后重新扫码。"); }
    }

    void post(Runnable action) { main.post(() -> { if (current == this) action.run(); }); }
    void update(Phase next, String text) {
        if (current != this) return;
        phase = next;
        detail = text;
        if (listener != null) listener.run();
    }
    void fail(String reason) { post(() -> end(reason)); }

    void end(String reason) {
        if (current != this) return;
        current = null;
        message = reason;
        stopped = true;
        if (service != null) service.finishSession();
        if (phase == Phase.SHARING) {
            main.postDelayed(() -> new Thread(channel::close).start(), 500);
            new Thread(() -> {
                try { channel.send(4, new byte[0]); } catch (IOException ignored) {}
                channel.close();
            }, "AirView stop").start();
        } else new Thread(channel::close, "AirView cancel").start();
        if (listener != null) listener.run();
    }
}
