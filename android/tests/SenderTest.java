package cc.cooskin.airview;

import com.google.zxing.BarcodeFormat;
import com.google.zxing.BinaryBitmap;
import com.google.zxing.PlanarYUVLuminanceSource;
import com.google.zxing.common.BitMatrix;
import com.google.zxing.common.HybridBinarizer;
import com.google.zxing.qrcode.QRCodeReader;
import com.google.zxing.qrcode.QRCodeWriter;
import java.nio.ByteBuffer;
import java.util.Arrays;

public final class SenderTest {
    private static void require(boolean condition, String reason) {
        if (!condition) throw new AssertionError(reason);
    }
    private static void reject(String code) {
        try { Pairing.parse(code); } catch (IllegalArgumentException expected) { return; }
        throw new AssertionError("An invalid pairing code was accepted");
    }
    private static void pairing() throws Exception {
        String pin = Pairing.newToken(), token = Pairing.newToken();
        String code = "airview://mirror?v=1&host=192.168.1.2&port=7106&pin=" + pin + "&token=" + token;
        BitMatrix qr = new QRCodeWriter().encode(code, BarcodeFormat.QR_CODE, 540, 540);
        byte[] y = new byte[540 * 540];
        for (int i = 0; i < y.length; i++) y[i] = qr.get(i % 540, i / 540) ? 0 : (byte)255;
        PlanarYUVLuminanceSource plane = new PlanarYUVLuminanceSource(y, 540, 540, 0, 0, 540, 540, false);
        Pairing parsed = Pairing.parse(new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(plane))).getText());
        require(parsed.host.equals("192.168.1.2") && parsed.pin.equals(pin) && parsed.token.equals(token), "QR pairing failed");
        for (String host : new String[]{"127.0.0.1", "localhost", "8.8.8.8", "172.32.1.4", "10.0.256.1", "10.00.0.1", "10.0.0.1."})
            reject(code.replace(parsed.host, host));
        for (String host : new String[]{"172.16.0.7", "172.31.254.123", "10.0.2.2"})
            require(host.equals(Pairing.parse(code.replace(parsed.host, host)).host), "Local address not accepted");
        reject(code.replace("7106", "7107"));
        reject(code + "&v=1");
        reject(code.substring(0, code.length() - 1));
        reject(code.replace("mirror", "mirror/extra"));
        reject(code.replace("v=1", "v=2"));
        reject(code + "#redirect");
        require(Pairing.deviceName(" \r\n\u200b ").equals("Android"), "Invalid model name fallback");
        require(Pairing.deviceName("测试手机".repeat(17)).length() == 64, "Long model name");
    }
    private static void media() {
        int[] portrait = Frames.fit(1440, 3200, 1920), wide = Frames.fit(3200, 1440, 1920);
        require(portrait[0] <= 1080 && portrait[1] == 1920 && wide[0] == 1920 && wide[1] == portrait[0], "Rotation or dimensions");
        require(Arrays.equals(Frames.fit(1920, 1080, 1280), new int[]{1280, 720}), "720p fallback");
        byte[] expected = {0,0,0,1,103,11,0,0,0,1,104,12};
        byte[] lengths = {0,0,0,2,103,11,0,0,0,2,104,12};
        require(Arrays.equals(expected, Frames.annexB(ByteBuffer.wrap(lengths))), "SPS/PPS conversion");
        require(Arrays.equals(expected, Frames.annexB(ByteBuffer.wrap(expected))), "Annex B passthrough");
        byte[] audio = Frames.adts(ByteBuffer.allocate(342));
        int packetLength = ((audio[3] & 3) << 11) | ((audio[4] & 255) << 3) | ((audio[5] & 255) >> 5);
        require(packetLength == 349 && audio.length == packetLength && audio[2] == 0x4c && (audio[3] & 0xc0) == 0x80,
            "ADTS frame is not stereo AAC-LC 48kHz");
    }
    public static void main(String[] args) throws Exception {
        pairing();
        media();
        System.out.println("Sender checks passed: QR round trip, private IPv4, invalid inputs, rotation, H264 and ADTS.");
    }
}
