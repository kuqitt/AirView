package cc.cooskin.airview;

import android.app.Activity;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.content.res.Configuration;
import android.graphics.Point;
import android.graphics.Rect;
import android.hardware.display.DisplayManager;
import android.media.projection.MediaProjection;
import android.media.projection.MediaProjectionManager;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.util.Size;
import android.view.Display;
import android.view.WindowManager;
import java.io.IOException;

@SuppressWarnings("deprecation") // Intent parcel and display fallbacks support Android 10.
public final class CastService extends Service {
    private static final String NOTIFICATION = "projection";
    private final Handler main = new Handler(Looper.getMainLooper());
    private Session session;
    private MediaProjection projection;
    private VideoStream video;
    private boolean audio;
    private final MediaProjection.Callback callback = new MediaProjection.Callback() {
        @Override public void onStop() { if (session != null) session.end("系统已停止共享。"); }
        @Override public void onCapturedContentResize(int width, int height) {
            if (video != null) video.resize(width, height);
        }
    };

    @Override public IBinder onBind(Intent intent) { return null; }
    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        Session active = Session.current;
        if (intent == null || active == null || !active.id.equals(intent.getStringExtra("id"))) {
            if (session == null) stopSelf(startId);
            return START_NOT_STICKY;
        }
        if ("stop".equals(intent.getAction())) {
            active.end("投屏已结束。");
            return START_NOT_STICKY;
        }
        if (session != null) return START_NOT_STICKY;
        session = active;
        session.service = this;
        try {
            startForeground(1, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION);
            Intent grant = intent.getParcelableExtra("grant");
            projection = getSystemService(MediaProjectionManager.class).getMediaProjection(Activity.RESULT_OK, grant);
            projection.registerCallback(callback, main);
            audio = session.audio;
            video = new VideoStream(active, projection, dimensions(), getResources().getDisplayMetrics().densityDpi, () -> {
                sharing();
                if (audio) {
                    AudioStream stream = new AudioStream(active, projection, () -> { audio = false; sharing(); });
                    new Thread(stream::run, "AirView media audio").start();
                }
            });
            new Thread(video::run, "AirView H264").start();
            main.postDelayed(this::watch, 1000);
        } catch (RuntimeException error) { active.end("系统未能开始共享，请重新连接并授权。"); }
        return START_NOT_STICKY;
    }
    private void sharing() {
        String status = audio ? "已开启媒体声音，部分应用可能不允许录制。" :
            (session.audio ? "媒体声音不可用，当前只共享画面。" : "当前只共享画面。");
        session.update(Session.Phase.SHARING, status + "可在此处或系统通知中停止投屏。");
    }
    private int elapsed;
    private void watch() {
        Session active = session;
        if (active == null || active.stopped) return;
        if (active.channel.stalled()) { active.end("网络已中断，请重新连接。"); return; }
        if (++elapsed % 7 == 0 && active.phase == Session.Phase.SHARING) {
            new Thread(() -> {
                try { active.channel.send(3, new byte[0]); }
                catch (IOException error) { active.fail("连接已中断，请重新连接。"); }
            }, "AirView keepalive").start();
        }
        main.postDelayed(this::watch, 1000);
    }
    private Notification notification() {
        NotificationManager manager = getSystemService(NotificationManager.class);
        manager.createNotificationChannel(new NotificationChannel(NOTIFICATION, "屏幕共享", NotificationManager.IMPORTANCE_LOW));
        int flags = PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT;
        PendingIntent show = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class), flags);
        Intent end = new Intent(this, CastService.class).setAction("stop").putExtra("id", session.id);
        PendingIntent stop = PendingIntent.getService(this, 1, end, flags);
        return new Notification.Builder(this, NOTIFICATION).setSmallIcon(R.drawable.casting).setOngoing(true)
            .setContentTitle("悦投正在共享屏幕").setContentText("点按返回悦投").setContentIntent(show)
            .addAction(new Notification.Action.Builder(null, "停止投屏", stop).build()).build();
    }
    private Size dimensions() {
        if (Build.VERSION.SDK_INT >= 30) {
            Rect bounds = getSystemService(WindowManager.class).getMaximumWindowMetrics().getBounds();
            return new Size(bounds.width(), bounds.height());
        }
        Point size = new Point();
        getSystemService(DisplayManager.class).getDisplay(Display.DEFAULT_DISPLAY).getRealSize(size);
        return new Size(size.x, size.y);
    }
    @Override public void onConfigurationChanged(Configuration config) {
        super.onConfigurationChanged(config);
        if (video != null && Build.VERSION.SDK_INT < 34) {
            Size size = dimensions();
            video.resize(size.getWidth(), size.getHeight());
        }
    }
    void finishSession() {
        main.removeCallbacksAndMessages(null);
        if (projection != null) {
            projection.unregisterCallback(callback);
            projection.stop();
            projection = null;
        }
        session = null;
        video = null;
        stopForeground(STOP_FOREGROUND_REMOVE);
        stopSelf();
    }
    @Override public void onDestroy() {
        if (session != null) session.end("投屏服务已停止。");
        super.onDestroy();
    }
}
