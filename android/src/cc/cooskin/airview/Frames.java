package cc.cooskin.airview;

import java.nio.ByteBuffer;

final class Frames {
    static byte[] annexB(ByteBuffer source) {
        byte[] data = new byte[source.remaining()];
        source.get(data);
        if (data.length >= 4 && data[0] == 0 && data[1] == 0 && (data[2] == 1 || (data[2] == 0 && data[3] == 1)))
            return data;
        // Android normally returns Annex B. Some hardware uses four-byte NAL lengths.
        ByteBuffer nal = ByteBuffer.wrap(data);
        while (nal.hasRemaining()) {
            if (nal.remaining() < 4) throw new IllegalArgumentException();
            int length = nal.getInt();
            if (length < 1 || length > nal.remaining()) throw new IllegalArgumentException();
            nal.putInt(nal.position() - 4, 1);
            nal.position(nal.position() + length);
        }
        return data;
    }

    static byte[] adts(ByteBuffer source) {
        int size = source.remaining() + 7;
        if (size <= 7 || size > 8191) throw new IllegalArgumentException();
        byte[] frame = new byte[size];
        // MPEG-4 AAC-LC, 48 kHz (index 3), stereo, no CRC, variable bitrate.
        frame[0] = (byte)0xff;
        frame[1] = (byte)0xf1;
        frame[2] = 0x4c;
        frame[3] = (byte)(0x80 | (size >> 11));
        frame[4] = (byte)(size >> 3);
        frame[5] = (byte)((size << 5) | 0x1f);
        frame[6] = (byte)0xfc;
        source.get(frame, 7, size - 7);
        return frame;
    }

    static int[] fit(int w, int h, int longEdge) {
        double scale = Math.min(1, Math.min((double)longEdge / Math.max(w, h),
            (double)(longEdge * 9 / 16) / Math.min(w, h)));
        return new int[] {Math.max(16, ((int)(w * scale) / 8) * 8), Math.max(16, ((int)(h * scale) / 8) * 8)};
    }
}
