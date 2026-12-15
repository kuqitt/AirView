package cc.cooskin.airview;

import android.app.Activity;
import android.content.Intent;
import android.graphics.ImageFormat;
import android.graphics.Matrix;
import android.graphics.SurfaceTexture;
import android.hardware.Camera;
import android.os.Bundle;
import android.view.TextureView;
import com.google.zxing.BinaryBitmap;
import com.google.zxing.PlanarYUVLuminanceSource;
import com.google.zxing.ReaderException;
import com.google.zxing.common.HybridBinarizer;
import com.google.zxing.qrcode.QRCodeReader;
import java.io.IOException;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** A single back-camera preview. Decode only the luma plane and never save it. */
@SuppressWarnings("deprecation")
public final class ScanActivity extends Activity implements TextureView.SurfaceTextureListener {
    private final ExecutorService decoder = Executors.newSingleThreadExecutor();
    private TextureView preview;
    private Camera camera;
    private boolean resumed;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(R.layout.scan);
        preview = findViewById(R.id.camera);
        preview.setSurfaceTextureListener(this);
        findViewById(R.id.cancel).setOnClickListener(v -> finish());
    }
    @Override protected void onResume() { super.onResume(); resumed = true; open(); }
    @Override protected void onPause() { resumed = false; release(); super.onPause(); }
    @Override protected void onDestroy() { decoder.shutdownNow(); super.onDestroy(); }
    @Override public void onSurfaceTextureAvailable(SurfaceTexture surface, int w, int h) { open(); }
    @Override public void onSurfaceTextureSizeChanged(SurfaceTexture surface, int w, int h) { release(); open(); }
    @Override public void onSurfaceTextureUpdated(SurfaceTexture surface) {}
    @Override public boolean onSurfaceTextureDestroyed(SurfaceTexture surface) { release(); return true; }

    private void open() {
        if (!resumed || camera != null || !preview.isAvailable()) return;
        try {
            Camera.CameraInfo info = new Camera.CameraInfo();
            for (int id = 0; id < Camera.getNumberOfCameras(); id++) {
                Camera.getCameraInfo(id, info);
                if (info.facing == Camera.CameraInfo.CAMERA_FACING_BACK) { camera = Camera.open(id); break; }
            }
            if (camera == null) throw new IOException();
            Camera.Parameters params = camera.getParameters();
            Camera.Size size = params.getPreviewSize();
            for (Camera.Size s : params.getSupportedPreviewSizes())
                if (Math.abs(s.width - 1280) < Math.abs(size.width - 1280)) size = s;
            params.setPreviewFormat(ImageFormat.NV21);
            params.setPreviewSize(size.width, size.height);
            List<String> modes = params.getSupportedFocusModes();
            if (modes != null && modes.contains(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE))
                params.setFocusMode(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE);
            camera.setParameters(params);
            int angle = (info.orientation - getWindowManager().getDefaultDisplay().getRotation() * 90 + 360) % 360;
            camera.setDisplayOrientation(angle);
            float aspect = angle % 180 == 0 ? (float)size.width / size.height : (float)size.height / size.width;
            float ratio = aspect * preview.getHeight() / preview.getWidth();
            Matrix crop = new Matrix();
            crop.setScale(Math.max(1f, ratio), Math.max(1f, 1f / ratio), preview.getWidth() / 2f, preview.getHeight() / 2f);
            preview.setTransform(crop);
            camera.setPreviewTexture(preview.getSurfaceTexture());
            camera.startPreview();
            sample(camera, size);
        } catch (IOException | RuntimeException error) { unavailable(); }
    }

    private void sample(Camera source, Camera.Size size) {
        if (source != camera || isFinishing()) return;
        try {
            source.setOneShotPreviewCallback((bytes, cam) -> {
                if (cam != camera || decoder.isShutdown()) return;
                decoder.execute(() -> {
                    try {
                        PlanarYUVLuminanceSource luma = new PlanarYUVLuminanceSource(bytes, size.width, size.height,
                            0, 0, size.width, size.height, false);
                        String code = new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(luma))).getText();
                        runOnUiThread(() -> {
                            if (camera != cam || isFinishing()) return;
                            setResult(RESULT_OK, new Intent().putExtra("code", code.length() <= 512 ? code : ""));
                            finish();
                        });
                    } catch (ReaderException | RuntimeException ignored) {
                        preview.postDelayed(() -> sample(cam, size), 125);
                    }
                });
            });
        } catch (RuntimeException error) { unavailable(); }
    }
    private void unavailable() { setResult(RESULT_FIRST_USER); finish(); }
    private void release() {
        Camera source = camera;
        camera = null;
        if (source != null) source.release();
    }
}
