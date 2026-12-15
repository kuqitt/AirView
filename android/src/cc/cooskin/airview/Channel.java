package cc.cooskin.airview;

import java.io.BufferedOutputStream;
import java.io.DataOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;

/** Exactly one pinned TLS channel per explicit pairing attempt. */
final class Channel implements AutoCloseable {
    private final Socket raw = new Socket();
    private SSLSocket tls;
    private DataOutputStream stream;
    private volatile long writingSince;

    private static final class PinnedPeer implements X509TrustManager {
        private final String pin;
        PinnedPeer(String pin) { this.pin = pin; }
        @Override public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
        @Override public void checkClientTrusted(X509Certificate[] chain, String type) throws CertificateException {
            throw new CertificateException();
        }
        @Override public void checkServerTrusted(X509Certificate[] chain, String type) throws CertificateException {
            if (chain == null || chain.length == 0) throw new CertificateException();
            try {
                chain[0].checkValidity();
                byte[] leaf = MessageDigest.getInstance("SHA-256").digest(chain[0].getEncoded());
                if (!pin.equals(Pairing.hex(leaf))) throw new CertificateException();
            } catch (GeneralSecurityException error) { throw new CertificateException("Unrecognized computer"); }
        }
    }

    void connect(Pairing pc, String hello) throws IOException, GeneralSecurityException {
        byte[] line = (hello + "\n").getBytes(StandardCharsets.UTF_8);
        if (line.length > 1024 || hello.indexOf('\n') != -1 || hello.indexOf('\r') != -1) throw new IOException();
        raw.setTcpNoDelay(true);
        raw.setSendBufferSize(96 * 1024);
        raw.connect(new InetSocketAddress(pc.host, Pairing.PORT), 5000);
        SSLContext context = SSLContext.getInstance("TLSv1.2");
        context.init(null, new TrustManager[]{new PinnedPeer(pc.pin)}, null);
        tls = (SSLSocket)context.getSocketFactory().createSocket(raw, pc.host, Pairing.PORT, true);
        tls.setEnabledProtocols(new String[]{"TLSv1.2"});
        tls.setSoTimeout(8000);
        tls.startHandshake();
        stream = new DataOutputStream(new BufferedOutputStream(tls.getOutputStream(), 16384));
        stream.write(line);
        stream.flush();
    }

    String approval() throws IOException {
        InputStream input = tls.getInputStream();
        StringBuilder line = new StringBuilder();
        long end = System.nanoTime() + 60_000_000_000L;
        while (line.length() < 32) {
            int left = (int)((end - System.nanoTime()) / 1_000_000);
            if (left < 1) throw new SocketTimeoutException();
            tls.setSoTimeout(left);
            int value = input.read();
            if (value == -1) break;
            if (value == '\n') {
                tls.setSoTimeout(0);
                return line.toString().trim();
            }
            line.append((char)value);
        }
        throw new IOException();
    }

    void awaitEnd() throws IOException { tls.getInputStream().read(); }

    boolean stalled() {
        long start = writingSince;
        return start != 0 && System.nanoTime() - start > 10_000_000_000L;
    }

    synchronized void send(int type, byte[] data) throws IOException {
        if ((type == 1 && (data.length < 1 || data.length > 4 * 1024 * 1024)) ||
            (type == 2 && (data.length < 1 || data.length > 65536)) ||
            ((type == 3 || type == 4) && data.length != 0)) throw new IOException();
        writingSince = System.nanoTime();
        try {
            stream.writeByte(type);
            stream.writeInt(data.length);
            stream.write(data);
            stream.flush();
        } finally { writingSince = 0; }
    }

    @Override public void close() {
        // Closing the underlying socket also interrupts a blocked TLS write.
        try { raw.close(); } catch (IOException ignored) {}
        if (tls != null) try { tls.close(); } catch (IOException ignored) {}
    }
}
