package cc.cooskin.airview;

import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioPlaybackCaptureConfiguration;
import android.media.AudioRecord;
import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaFormat;
import android.media.projection.MediaProjection;
import java.io.IOException;
import java.nio.ByteBuffer;

/** Only Android playback capture is used. There is no microphone fallback. */
final class AudioStream {
    private static final int RATE = 48000;
    private final Session session;
    private final MediaProjection projection;
    private final Runnable unavailable;

    AudioStream(Session session, MediaProjection projection, Runnable unavailable) {
        this.session = session;
        this.projection = projection;
        this.unavailable = unavailable;
    }

    void run() {
        AudioRecord recorder = null;
        MediaCodec codec = null;
        try {
            AudioPlaybackCaptureConfiguration config = new AudioPlaybackCaptureConfiguration.Builder(projection)
                .addMatchingUsage(AudioAttributes.USAGE_MEDIA).addMatchingUsage(AudioAttributes.USAGE_GAME)
                .addMatchingUsage(AudioAttributes.USAGE_UNKNOWN).build();
            AudioFormat pcm = new AudioFormat.Builder().setSampleRate(RATE).setChannelMask(AudioFormat.CHANNEL_IN_STEREO)
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build();
            int minimum = AudioRecord.getMinBufferSize(RATE, pcm.getChannelMask(), pcm.getEncoding());
            recorder = new AudioRecord.Builder().setAudioPlaybackCaptureConfig(config).setAudioFormat(pcm)
                .setBufferSizeInBytes(Math.max(16384, minimum * 2)).build();
            MediaFormat format = MediaFormat.createAudioFormat(MediaFormat.MIMETYPE_AUDIO_AAC, RATE, 2);
            format.setInteger(MediaFormat.KEY_AAC_PROFILE, MediaCodecInfo.CodecProfileLevel.AACObjectLC);
            format.setInteger(MediaFormat.KEY_BIT_RATE, 128000);
            codec = MediaCodec.createEncoderByType(MediaFormat.MIMETYPE_AUDIO_AAC);
            codec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);
            codec.start();
            recorder.startRecording();
            if (recorder.getRecordingState() != AudioRecord.RECORDSTATE_RECORDING) throw new IOException();
            long samples = 0;
            MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
            while (!session.stopped) {
                int input = codec.dequeueInputBuffer(5000);
                if (input >= 0) {
                    ByteBuffer buffer = codec.getInputBuffer(input);
                    int count = recorder.read(buffer, Math.min(buffer.capacity(), 4096), AudioRecord.READ_BLOCKING);
                    if (count <= 0) throw new IOException();
                    codec.queueInputBuffer(input, 0, count, samples * 1000000 / RATE, 0);
                    samples += count / 4;
                }
                int output;
                while ((output = codec.dequeueOutputBuffer(info, 0)) >= 0) {
                    try {
                        if (info.size > 0 && (info.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) == 0 && !session.stopped)
                            session.channel.send(2, Frames.adts(codec.getOutputBuffer(output)));
                    } finally { codec.releaseOutputBuffer(output, false); }
                }
            }
        } catch (IOException | RuntimeException error) { session.post(unavailable); }
        finally {
            if (recorder != null) recorder.release();
            if (codec != null) codec.release();
        }
    }
}
