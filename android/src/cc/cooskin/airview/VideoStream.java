package cc.cooskin.airview;

import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaFormat;
import android.media.projection.MediaProjection;
import android.os.Bundle;
import android.os.SystemClock;
import android.util.Size;
import android.view.Surface;
import java.io.IOException;
import java.nio.ByteBuffer;

/** One display per projection. Only replace the encoder surface on rotation. */
final class VideoStream {
    private final Session session;
    private final MediaProjection projection;
    private final int dpi;
    private final Runnable firstFrame;
    private volatile Size requested;
    private VirtualDisplay display;
    private MediaCodec codec;
    private Surface surface;
    private int bitrate = 5_000_000;
    private int slowWrites;
    private long lastSlow;
    private boolean started;

    VideoStream(Session session, MediaProjection projection, Size size, int dpi, Runnable firstFrame) {
        this.session = session;
        this.projection = projection;
        this.requested = size;
        this.dpi = dpi;
        this.firstFrame = firstFrame;
    }
    void resize(int w, int h) { if (w > 0 && h > 0) requested = new Size(w, h); }

    private void releaseCodec() {
        if (surface != null) { surface.release(); surface = null; }
        if (codec != null) { codec.release(); codec = null; }
    }
    private void start(Size target) throws IOException {
        if (display != null) display.setSurface(null);
        releaseCodec();
        int[] chosen = null;
        for (int edge : new int[]{1920, 1280, 960}) {
            int[] size = Frames.fit(target.getWidth(), target.getHeight(), edge);
            try {
                MediaFormat format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, size[0], size[1]);
                format.setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface);
                format.setInteger(MediaFormat.KEY_BIT_RATE, bitrate);
                format.setInteger(MediaFormat.KEY_FRAME_RATE, 30);
                format.setFloat(MediaFormat.KEY_MAX_FPS_TO_ENCODER, 30f);
                format.setLong(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER, 1_000_000L);
                format.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 1);
                format.setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0);
                codec = MediaCodec.createEncoderByType(MediaFormat.MIMETYPE_VIDEO_AVC);
                codec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);
                surface = codec.createInputSurface();
                codec.start();
                chosen = size;
                break;
            } catch (RuntimeException | IOException error) { releaseCodec(); }
        }
        if (chosen == null) throw new IOException();
        if (display == null) {
            display = projection.createVirtualDisplay("AirView", chosen[0], chosen[1], dpi,
                DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, surface, null, null);
            if (display == null) throw new IOException();
        } else {
            display.resize(chosen[0], chosen[1], dpi);
            display.setSurface(surface);
        }
    }

    private void send(ByteBuffer buffer, boolean picture) throws IOException {
        if (buffer == null || !buffer.hasRemaining() || session.stopped) return;
        long begin = SystemClock.elapsedRealtime();
        session.channel.send(1, Frames.annexB(buffer));
        long now = SystemClock.elapsedRealtime();
        if (!picture) return;
        if (!started) {
            started = true;
            lastSlow = now;
            session.post(firstFrame);
        }
        int adjusted = bitrate;
        if (now - begin > 80) {
            lastSlow = now;
            if (++slowWrites >= 3) {
                adjusted = Math.max(900_000, bitrate * 2 / 3);
                slowWrites = 0;
            }
        } else if (now - lastSlow > 12_000) {
            slowWrites = 0;
            adjusted = Math.min(5_000_000, bitrate + 500_000);
            lastSlow = now;
        }
        if (adjusted != bitrate) {
            Bundle params = new Bundle();
            params.putInt(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE, adjusted);
            try { codec.setParameters(params); } catch (IllegalArgumentException ignored) {}
            bitrate = adjusted;
        }
    }

    void run() {
        Size active = null;
        MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
        try {
            while (!session.stopped) {
                if (!requested.equals(active)) {
                    active = requested;
                    start(active);
                }
                int index = codec.dequeueOutputBuffer(info, 25_000);
                if (index == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                    MediaFormat format = codec.getOutputFormat();
                    send(format.getByteBuffer("csd-0"), false);
                    send(format.getByteBuffer("csd-1"), false);
                } else if (index >= 0) {
                    try {
                        if (info.size > 0) send(codec.getOutputBuffer(index), (info.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) == 0);
                        if ((info.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) throw new IOException();
                    } finally { codec.releaseOutputBuffer(index, false); }
                }
            }
        } catch (IOException | RuntimeException error) {
            session.fail("无法继续发送画面，请检查网络和屏幕共享权限后重试。");
        } finally {
            if (display != null) display.release();
            releaseCodec();
        }
    }
}
