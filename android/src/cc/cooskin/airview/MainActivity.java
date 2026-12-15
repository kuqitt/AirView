package cc.cooskin.airview;

import android.Manifest;
import android.app.Activity;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.res.Configuration;
import android.media.projection.MediaProjectionManager;
import android.os.Build;
import android.os.Bundle;
import android.widget.Button;
import android.widget.Switch;
import android.widget.TextView;
import static android.view.View.GONE;
import static android.view.View.VISIBLE;

public final class MainActivity extends Activity {
    private static final int CAMERA = 10, QR = 11, SOUND = 12, PROJECTION = 13, NOTIFY = 14;
    private TextView title, detail;
    private Button primary, secondary, forget;
    private Switch sound;
    private Pairing scanned;
    private boolean foreground;
    private String grantFor;
    private final Runnable observer = this::render;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(R.layout.main);
        title = findViewById(R.id.title);
        detail = findViewById(R.id.detail);
        primary = findViewById(R.id.primary);
        secondary = findViewById(R.id.secondary);
        forget = findViewById(R.id.forget);
        sound = findViewById(R.id.audio);
        fitContent(getResources().getConfiguration());
        sound.setChecked(getPreferences(MODE_PRIVATE).getBoolean("shareAudio", false) && granted(Manifest.permission.RECORD_AUDIO));
        sound.setOnCheckedChangeListener((button, value) -> {
            if (value && !granted(Manifest.permission.RECORD_AUDIO)) {
                requestPermissions(new String[]{ Manifest.permission.RECORD_AUDIO }, SOUND);
            } else getPreferences(MODE_PRIVATE).edit().putBoolean("shareAudio", value).apply();
        });
        forget.setOnClickListener(v -> {
            Session.forget(this);
            Session.message = "已忘记上次的电脑。";
            render();
        });
        if (state != null) grantFor = state.getString("grantFor");
        acceptIntent(getIntent());
    }
    private void fitContent(Configuration config) {
        findViewById(R.id.devices).setVisibility(config.screenHeightDp < 570 || config.fontScale >= 1.5f ? GONE : VISIBLE);
    }
    @Override public void onConfigurationChanged(Configuration config) {
        super.onConfigurationChanged(config);
        fitContent(config);
    }
    @Override protected void onSaveInstanceState(Bundle out) {
        out.putString("grantFor", grantFor);
        super.onSaveInstanceState(out);
    }
    @Override protected void onNewIntent(Intent intent) { super.onNewIntent(intent); acceptIntent(intent); }
    private void acceptIntent(Intent intent) {
        if (Intent.ACTION_VIEW.equals(intent.getAction())) {
            String code = intent.getDataString();
            setIntent(new Intent());
            if (Session.current == null) select(code);
        }
    }
    private void select(String code) {
        Session.message = null;
        try { scanned = Pairing.parse(code); }
        catch (IllegalArgumentException error) {
            scanned = null;
            Session.message = "这不是悦投安卓配对码，请在电脑端「Android」中重新扫码。";
        }
        render();
    }
    @Override protected void onStart() { super.onStart(); Session.listener = observer; render(); }
    @Override protected void onResume() { super.onResume(); foreground = true; render(); }
    @Override protected void onPause() { foreground = false; super.onPause(); }
    @Override protected void onStop() {
        if (Session.listener == observer) Session.listener = null;
        super.onStop();
    }
    @Override protected void onDestroy() {
        if (isFinishing() && Session.current != null && Session.current.service == null)
            Session.current.end("已取消连接。");
        super.onDestroy();
    }
    private boolean granted(String name) { return checkSelfPermission(name) == PackageManager.PERMISSION_GRANTED; }
    private void scan() {
        if (!granted(Manifest.permission.CAMERA)) requestPermissions(new String[]{ Manifest.permission.CAMERA }, CAMERA);
        else startActivityForResult(new Intent(this, ScanActivity.class), QR);
    }
    private void connect(Pairing target, boolean reconnect) {
        if (Session.current != null || target == null) return;
        scanned = null;
        new Session(this, target, reconnect, sound.isChecked() && granted(Manifest.permission.RECORD_AUDIO));
    }
    private void render() {
        Session session = Session.current;
        Pairing prior = Session.last(this);
        sound.setVisibility(session == null ? VISIBLE : GONE);
        findViewById(R.id.privacy).setVisibility(session == null ? VISIBLE : GONE);
        forget.setVisibility(session == null && prior != null && scanned == null ? VISIBLE : GONE);
        secondary.setVisibility(GONE);
        if (session != null) {
            boolean sharing = session.phase == Session.Phase.SHARING;
            switch (session.phase) {
                case WAITING: title.setText("等待电脑确认"); break;
                case APPROVED: case REQUESTING: title.setText("确认屏幕共享"); break;
                case STARTING: title.setText("正在准备画面"); break;
                case SHARING: title.setText("正在投屏"); break;
                default: title.setText("正在连接电脑");
            }
            detail.setText(session.detail);
            primary.setText(sharing ? "停止投屏" : "取消连接");
            primary.setOnClickListener(v -> session.end(sharing ? "投屏已结束。" : "已取消连接。"));
            if (session.phase == Session.Phase.APPROVED && foreground) {
                grantFor = session.id;
                session.update(Session.Phase.REQUESTING, "请在系统窗口选择共享范围。受保护的内容可能不会显示。");
                if (Build.VERSION.SDK_INT >= 33 && !granted(Manifest.permission.POST_NOTIFICATIONS))
                    requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, NOTIFY);
                else requestScreen();
            }
            return;
        }
        String message = Session.message != null ? Session.message + "\n" : "";
        if (scanned != null) {
            title.setText("连接这台电脑？");
            detail.setText(message + "电脑地址：" + scanned.host + "\n仅在你信任的电脑上确认，随后由你选择共享范围。");
            primary.setText("请求连接");
            primary.setOnClickListener(v -> connect(scanned, false));
            secondary.setVisibility(VISIBLE);
            secondary.setText("取消");
            secondary.setOnClickListener(v -> { scanned = null; render(); });
        } else {
            title.setText("投屏到电脑");
            detail.setText(message + (prior == null ? "连接同一路由器，扫描电脑端「无线投屏」中 Android 的配对码。"
                : "上次的电脑：" + prior.host + "\n连接后需要在电脑上确认。"));
            primary.setText(prior == null ? "扫描配对码" : "连接上次的电脑");
            primary.setOnClickListener(v -> { if (prior == null) scan(); else connect(prior, true); });
            if (prior != null) {
                secondary.setVisibility(VISIBLE);
                secondary.setText("重新扫码");
                secondary.setOnClickListener(v -> scan());
            }
        }
    }

    @Override public void onRequestPermissionsResult(int request, String[] names, int[] results) {
        super.onRequestPermissionsResult(request, names, results);
        if (request == NOTIFY) { requestScreen(); return; }
        if (request == CAMERA) {
            if (granted(Manifest.permission.CAMERA)) { scan(); return; }
            Session.message = "没有相机权限，请在系统设置中允许，或用系统相机扫码打开悦投。";
        } else if (request == SOUND && !granted(Manifest.permission.RECORD_AUDIO)) {
            sound.setChecked(false);
            Session.message = "未授予音频权限，本次只共享画面。";
        } else if (request == SOUND) {
            getPreferences(MODE_PRIVATE).edit().putBoolean("shareAudio", true).apply();
            Session.message = null;
        }
        render();
    }
    private void requestScreen() {
        Session current = Session.current;
        if (current == null || !current.id.equals(grantFor)) return;
        try {
            MediaProjectionManager manager = getSystemService(MediaProjectionManager.class);
            startActivityForResult(manager.createScreenCaptureIntent(), PROJECTION);
        } catch (RuntimeException e) { current.end("此设备无法启动屏幕共享。"); }
    }
    @Override protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if (request == QR) {
            if (result == RESULT_OK && data != null) select(data.getStringExtra("code"));
            else if (result == RESULT_FIRST_USER) Session.message = "相机不可用，请关闭占用相机的应用后重试。";
            return;
        }
        Session session = Session.current;
        if (request != PROJECTION || session == null || !session.id.equals(grantFor)) return;
        grantFor = null;
        if (result != RESULT_OK || data == null) { session.end("已取消屏幕共享。"); return; }
        session.update(Session.Phase.STARTING, "正在建立安全的视频传输。");
        try {
            startForegroundService(new Intent(this, CastService.class).putExtra("id", session.id).putExtra("grant", data));
        } catch (RuntimeException e) { session.end("无法启动共享服务，请回到悦投重新连接。"); }
    }
}
