package vn.spduy.lanshare;

import java.io.*;
import java.math.BigInteger;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.spec.*;
import java.util.Arrays;
import java.util.concurrent.atomic.AtomicInteger;
import javax.crypto.Cipher;
import javax.crypto.KeyAgreement;
import javax.crypto.Mac;
import javax.crypto.spec.IvParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/** Cùng giao thức LS03 với windows/Proto.cs (mô tả ở đó). Chỉ dùng Java thuần để test được trên máy tính. */
public final class Proto {
    public static final int TCP_PORT = 45454;
    public static final int UDP_PORT = 45455;
    public static final int MAX_TEXT = 1 << 20;
    private static final int TIMEOUT = 30000;
    private static final int MAX_FAILS = 5;
    private static final int CHUNK = 65536;
    private static final AtomicInteger fails = new AtomicInteger();

    public static void resetFails() { fails.set(0); }

    /** Một lượt gửi/nhận: để huỷ và đếm số byte đã đi. */
    public static class Job {
        public volatile boolean cancelled;
        public volatile long done, total;
        public Runnable progress;
        private volatile Socket current;

        public void attach(Socket socket) throws IOException {
            current = socket;
            if (cancelled) socket.close();
        }

        public void cancel() {
            cancelled = true;
            Socket socket = current;
            try {
                if (socket != null) socket.close();
            } catch (IOException ignored) {
            }
        }

        void add(long bytes) {
            done += bytes;
            if (progress != null) progress.run();
        }
    }

    public interface Sink {
        /** Đường dẫn tương đối đã làm sạch, dùng "/". */
        OutputStream open(String path) throws IOException;
        /** Gọi đúng một lần sau open(); ok = false thì xoá file dở dang. */
        void close(boolean ok) throws IOException;
    }

    public static final class Received {
        public String sender, path, text;
    }

    /** Trả về mã của máy nhận. */
    public static String send(String host, int port, int pin, int kind, String name, InputStream data, long size,
                              Peers book, Job job) throws IOException {
        if (job.cancelled) throw new IOException("Đã huỷ");
        try (Socket socket = new Socket()) {
            job.attach(socket);
            socket.connect(new InetSocketAddress(host, port), 5000);
            socket.setSoTimeout(TIMEOUT);
            DataOutputStream out = new DataOutputStream(new BufferedOutputStream(socket.getOutputStream(), CHUNK + 128));
            DataInputStream in = new DataInputStream(socket.getInputStream());

            KeyPair pair = newKey();
            byte[] mine = publicKey(pair);
            out.writeBytes("LS03");
            out.write(mine);
            out.flush();
            byte[] theirs = read(in, 64);
            Channel channel = new Channel(in, out, agree(pair, theirs), "c2s", "s2c");

            DataInputStream intro = channel.message();
            String id = Peers.hex(read(intro, 16));
            String peer = readString(intro);
            byte[] key = book.key(id);
            byte[] myId = Peers.bytes(book.myId);

            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            DataOutputStream head = new DataOutputStream(bytes);
            head.write(myId);
            writeString(head, book.myName);
            head.writeInt(pin);
            head.write(key == null ? new byte[32] : proof(key, mine, theirs));
            head.writeByte(kind);
            writeString(head, name);
            head.writeLong(size);
            channel.send(bytes.toByteArray());

            byte[] reply = channel.receive();
            if (reply[0] == 1) throw new IOException(pin == 0 ? "Nhập PIN của " + peer + " (chỉ cần lần đầu)" : "Sai PIN");
            if (reply[0] == 2) throw new IOException("Máy nhận đã khoá do sai PIN nhiều lần, hãy đổi PIN bên đó");
            if (reply[1] == 1) book.save(id, peer, host, Arrays.copyOfRange(reply, 2, 18));
            else book.seen(id, peer, host);

            byte[] buffer = new byte[CHUNK];
            for (long left = size; left > 0; ) {
                int n = data.read(buffer, 0, (int) Math.min(CHUNK, left));
                if (n < 0) throw new IOException("File bị thay đổi trong lúc gửi");
                if (n == 0) continue;
                channel.send(buffer, n);
                left -= n;
                job.add(n);
            }
            channel.receive();
            return id;
        }
    }

    /** Nhận một mục. File ghi qua sink, văn bản trả về trong text. */
    public static Received receive(Socket socket, int pin, Sink sink, Peers book, Job job) throws IOException {
        try (Socket s = socket) {
            job.attach(s);
            s.setSoTimeout(TIMEOUT);
            DataInputStream in = new DataInputStream(new BufferedInputStream(s.getInputStream(), CHUNK + 128));
            DataOutputStream out = new DataOutputStream(new BufferedOutputStream(s.getOutputStream()));
            String from = s.getInetAddress().getHostAddress();
            if (!"LS03".equals(new String(read(in, 4), StandardCharsets.US_ASCII)))
                throw new IOException("Kết nối lạ hoặc máy gửi dùng bản cũ");
            byte[] theirs = read(in, 64);

            KeyPair pair = newKey();
            byte[] mine = publicKey(pair);
            out.write(mine);
            out.flush();
            Channel channel = new Channel(in, out, agree(pair, theirs), "s2c", "c2s");

            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            DataOutputStream intro = new DataOutputStream(bytes);
            intro.write(Peers.bytes(book.myId));
            writeString(intro, book.myName);
            channel.send(bytes.toByteArray());

            DataInputStream head = channel.message();
            byte[] senderId = read(head, 16);
            String id = Peers.hex(senderId);
            Received result = new Received();
            result.sender = readString(head);
            int got = head.readInt();
            byte[] given = read(head, 32);
            int kind = head.readUnsignedByte();
            String name = readString(head);
            long size = head.readLong();

            byte[] key = book.key(id);
            boolean trusted = key != null && MessageDigest.isEqual(proof(key, theirs, mine), given);
            if (!trusted) {
                if (got == 0) {
                    channel.send(new byte[]{1, 0});
                    throw new IOException(result.sender + " chưa được lưu, cần nhập PIN bên máy gửi");
                }
                if (fails.get() >= MAX_FAILS) {
                    channel.send(new byte[]{2, 0});
                    throw new IOException("Đã khoá do sai PIN nhiều lần, hãy đổi PIN");
                }
                if (got != pin) {
                    fails.incrementAndGet();
                    try { Thread.sleep(1000); } catch (InterruptedException e) { throw new IOException(e); }
                    channel.send(new byte[]{1, 0});
                    throw new IOException("Có máy gửi sai PIN");
                }
            }
            if (size < 0 || kind > 1 || (kind == 1 && size > MAX_TEXT)) throw new IOException("Dữ liệu không hợp lệ");
            job.total = size;

            ByteArrayOutputStream reply = new ByteArrayOutputStream();
            reply.write(0);
            if (trusted) {
                book.seen(id, result.sender, from);
                reply.write(0);
            } else {
                byte[] fresh = Peers.random(16);
                book.save(id, result.sender, from, fresh);
                reply.write(1);
                reply.write(fresh);
            }

            if (kind == 1) {
                channel.send(reply.toByteArray());
                ByteArrayOutputStream text = new ByteArrayOutputStream();
                pull(channel, text, size, job);
                result.text = new String(text.toByteArray(), StandardCharsets.UTF_8);
            } else {
                result.path = safePath(name);
                OutputStream file = sink.open(result.path);
                boolean ok = false;
                try {
                    try (OutputStream f = file) {
                        channel.send(reply.toByteArray());
                        pull(channel, f, size, job);
                    }
                    ok = true;
                } finally {
                    sink.close(ok);
                }
            }
            channel.send(new byte[]{0});
            return result;
        }
    }

    private static void pull(Channel channel, OutputStream to, long size, Job job) throws IOException {
        for (long left = size; left > 0; ) {
            byte[] data = channel.receive();
            if (data.length == 0 || data.length > left) throw new IOException("Dữ liệu không hợp lệ");
            to.write(data);
            left -= data.length;
            job.add(data.length);
        }
    }

    public static String safeName(String name) {
        name = name.substring(Math.max(name.lastIndexOf('/'), name.lastIndexOf('\\')) + 1);
        name = name.replaceAll("[\\x00-\\x1f:*?\"<>|]", "_");
        if (name.length() > 100) name = name.substring(name.length() - 100);
        return name.isEmpty() || name.equals(".") || name.equals("..") ? "file" : name;
    }

    /** Đường dẫn tương đối an toàn: bỏ "..", ký tự lạ; tối đa 16 cấp. */
    public static String safePath(String path) {
        java.util.List<String> parts = new java.util.ArrayList<>();
        for (String part : path.split("[/\\\\]"))
            if (!part.isEmpty() && !part.equals(".") && !part.equals("..")) parts.add(safeName(part));
        if (parts.isEmpty()) return "file";
        return String.join("/", parts.subList(Math.max(0, parts.size() - 16), parts.size()));
    }

    // ----- Mã hoá -----

    private static KeyPair newKey() throws IOException {
        try {
            KeyPairGenerator generator = KeyPairGenerator.getInstance("EC");
            generator.initialize(new ECGenParameterSpec("secp256r1"));
            return generator.generateKeyPair();
        } catch (GeneralSecurityException e) {
            throw new IOException(e);
        }
    }

    private static byte[] publicKey(KeyPair pair) {
        ECPoint point = ((java.security.interfaces.ECPublicKey) pair.getPublic()).getW();
        byte[] out = new byte[64];
        put(point.getAffineX(), out, 0);
        put(point.getAffineY(), out, 32);
        return out;
    }

    private static void put(BigInteger value, byte[] out, int at) {
        byte[] bytes = value.toByteArray();
        int skip = Math.max(0, bytes.length - 32);
        System.arraycopy(bytes, skip, out, at + 32 - (bytes.length - skip), bytes.length - skip);
    }

    private static byte[] agree(KeyPair pair, byte[] theirs) throws IOException {
        try {
            AlgorithmParameters parameters = AlgorithmParameters.getInstance("EC");
            parameters.init(new ECGenParameterSpec("secp256r1"));
            ECPoint point = new ECPoint(new BigInteger(1, Arrays.copyOfRange(theirs, 0, 32)),
                    new BigInteger(1, Arrays.copyOfRange(theirs, 32, 64)));
            PublicKey key = KeyFactory.getInstance("EC").generatePublic(
                    new ECPublicKeySpec(point, parameters.getParameterSpec(ECParameterSpec.class)));
            KeyAgreement agreement = KeyAgreement.getInstance("ECDH");
            agreement.init(pair.getPrivate());
            agreement.doPhase(key, true);
            return sha(agreement.generateSecret());
        } catch (GeneralSecurityException e) {
            throw new IOException(e);
        }
    }

    private static byte[] sha(byte[]... parts) throws IOException {
        try {
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            for (byte[] part : parts) digest.update(part);
            return digest.digest();
        } catch (GeneralSecurityException e) {
            throw new IOException(e);
        }
    }

    private static Mac hmac(byte[] key) throws IOException {
        try {
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(key, "HmacSHA256"));
            return mac;
        } catch (GeneralSecurityException e) {
            throw new IOException(e);
        }
    }

    private static byte[] proof(byte[] key, byte[] clientKey, byte[] serverKey) throws IOException {
        return hmac(key).doFinal(sha(clientKey, serverKey));
    }

    /** Khung: int32 độ dài | IV 16 | bản mã | HMAC 32 (tính cả số thứ tự khung). */
    private static final class Channel {
        private final DataInputStream in;
        private final DataOutputStream out;
        private final SecretKeySpec sendKey, receiveKey;
        private final Mac sendMac, receiveMac;
        private final Cipher cipher;
        private final SecureRandom random = new SecureRandom();
        private long sent, got;

        Channel(DataInputStream in, DataOutputStream out, byte[] secret, String outgoing, String incoming)
                throws IOException {
            this.in = in;
            this.out = out;
            sendKey = new SecretKeySpec(sha(secret, ascii(outgoing + "-enc")), "AES");
            receiveKey = new SecretKeySpec(sha(secret, ascii(incoming + "-enc")), "AES");
            sendMac = hmac(sha(secret, ascii(outgoing + "-mac")));
            receiveMac = hmac(sha(secret, ascii(incoming + "-mac")));
            try {
                cipher = Cipher.getInstance("AES/CBC/PKCS5Padding");
            } catch (GeneralSecurityException e) {
                throw new IOException(e);
            }
        }

        private static byte[] ascii(String text) {
            return text.getBytes(StandardCharsets.US_ASCII);
        }

        private static byte[] mac(Mac mac, long sequence, byte[] body) {
            mac.update(java.nio.ByteBuffer.allocate(12).putLong(sequence).putInt(body.length).array());
            return mac.doFinal(body);
        }

        void send(byte[] data) throws IOException {
            send(data, data.length);
        }

        void send(byte[] data, int count) throws IOException {
            try {
                byte[] iv = new byte[16];
                random.nextBytes(iv);
                cipher.init(Cipher.ENCRYPT_MODE, sendKey, new IvParameterSpec(iv));
                byte[] encrypted = cipher.doFinal(data, 0, count);
                byte[] body = Arrays.copyOf(iv, 16 + encrypted.length);
                System.arraycopy(encrypted, 0, body, 16, encrypted.length);
                out.writeInt(body.length);
                out.write(body);
                out.write(mac(sendMac, sent++, body));
                out.flush();
            } catch (GeneralSecurityException e) {
                throw new IOException(e);
            }
        }

        byte[] receive() throws IOException {
            int length = in.readInt();
            if (length < 32 || length > MAX_TEXT + 64) throw new IOException("Dữ liệu không hợp lệ");
            byte[] body = read(in, length);
            byte[] given = read(in, 32);
            if (!MessageDigest.isEqual(mac(receiveMac, got++, body), given))
                throw new IOException("Dữ liệu bị sửa trên đường truyền");
            try {
                cipher.init(Cipher.DECRYPT_MODE, receiveKey, new IvParameterSpec(body, 0, 16));
                return cipher.doFinal(body, 16, body.length - 16);
            } catch (GeneralSecurityException e) {
                throw new IOException(e);
            }
        }

        DataInputStream message() throws IOException {
            return new DataInputStream(new ByteArrayInputStream(receive()));
        }
    }

    private static byte[] read(DataInputStream in, int count) throws IOException {
        byte[] data = new byte[count];
        in.readFully(data);
        return data;
    }

    private static void writeString(DataOutputStream out, String text) throws IOException {
        byte[] data = text.getBytes(StandardCharsets.UTF_8);
        out.writeShort(data.length);
        out.write(data);
    }

    private static String readString(DataInputStream in) throws IOException {
        return new String(read(in, in.readUnsignedShort()), StandardCharsets.UTF_8);
    }
}
