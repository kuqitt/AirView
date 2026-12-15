package cc.cooskin.airview;

import java.io.IOException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.util.HashMap;
import java.util.Map;

/** Strictly numeric LAN destinations; no DNS, URL redirects or cloud fallback. */
final class Pairing {
    static final int PORT = 7106;
    final String host, pin, token;

    Pairing(String host, String pin, String token) {
        if (!local(host) || pin == null || !pin.matches("[0-9a-f]{64}") ||
            token == null || !token.matches("[0-9a-f]{64}")) throw new IllegalArgumentException();
        this.host = host;
        this.pin = pin;
        this.token = token;
    }

    static Pairing parse(String code) {
        if (code == null || code.length() > 512) throw new IllegalArgumentException();
        URI uri = URI.create(code);
        if (!"airview".equals(uri.getScheme()) || !"mirror".equals(uri.getRawAuthority()) ||
            !"".equals(uri.getRawPath()) || uri.getRawFragment() != null || uri.getRawQuery() == null)
            throw new IllegalArgumentException();
        Map<String, String> args = new HashMap<>();
        for (String field : uri.getRawQuery().split("&", -1)) {
            int eq = field.indexOf('=');
            if (eq < 1 || args.put(field.substring(0, eq), field.substring(eq + 1)) != null)
                throw new IllegalArgumentException();
        }
        if (args.size() != 5 || !"1".equals(args.get("v")) || !String.valueOf(PORT).equals(args.get("port")))
            throw new IllegalArgumentException();
        return new Pairing(args.get("host"), args.get("pin"), args.get("token"));
    }

    static boolean local(String address) {
        if (address == null) return false;
        String[] parts = address.split("\\.", -1);
        if (parts.length != 4) return false;
        for (String part : parts)
            if (!part.matches("0|[1-9][0-9]{0,2}") || Integer.parseInt(part) > 255) return false;
        int a = Integer.parseInt(parts[0]), b = Integer.parseInt(parts[1]);
        return a == 10 || (a == 192 && b == 168) || (a == 172 && b >= 16 && b <= 31);
    }

    static String hex(byte[] bytes) {
        StringBuilder output = new StringBuilder(bytes.length * 2);
        for (byte b : bytes) output.append(Character.forDigit((b >>> 4) & 15, 16)).append(Character.forDigit(b & 15, 16));
        return output.toString();
    }

    static String newToken() {
        byte[] token = new byte[32];
        new SecureRandom().nextBytes(token);
        return hex(token);
    }

    static String deviceName(String model) {
        StringBuilder name = new StringBuilder();
        for (int i = 0; i < model.length() && name.length() < 64; ++i) {
            char ch = model.charAt(i);
            int type = Character.getType(ch);
            if (type != Character.CONTROL && type != Character.FORMAT && type != Character.SURROGATE) name.append(ch);
        }
        String trimmed = name.toString().trim();
        return trimmed.isEmpty() ? "Android" : trimmed;
    }

    // The reply is only an address hint. The TLS peer must still match the pin.
    Pairing discover() {
        String expected = "AIRVIEW_MIRROR_V1 " + pin + " " + PORT;
        byte[] query = "AIRVIEW_DISCOVER_V1".getBytes(StandardCharsets.US_ASCII);
        try (DatagramSocket socket = new DatagramSocket()) {
            socket.setBroadcast(true);
            socket.send(new DatagramPacket(query, query.length, InetAddress.getByName("255.255.255.255"), PORT));
            long until = System.nanoTime() + 1_500_000_000L;
            byte[] buffer = new byte[128];
            while (true) {
                int left = (int)((until - System.nanoTime()) / 1_000_000);
                if (left < 1) break;
                socket.setSoTimeout(left);
                DatagramPacket packet = new DatagramPacket(buffer, buffer.length);
                socket.receive(packet);
                String address = packet.getAddress().getHostAddress();
                if (local(address) && expected.equals(new String(buffer, 0, packet.getLength(), StandardCharsets.US_ASCII)))
                    return new Pairing(address, pin, token);
            }
        } catch (IOException | SecurityException ignored) { /* Some access points filter broadcasts. */ }
        return this;
    }
}
