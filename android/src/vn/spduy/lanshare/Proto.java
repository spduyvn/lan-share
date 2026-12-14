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

/** Cùng giao thức LS04 với windows/Proto.cs (mô tả ở đó). Chỉ dùng Java thuần để test được trên máy tính. */
public final class Proto {
    public static final int TCP_PORT = 45454;
    public static final int UDP_PORT = 45455;
    public static final int MAX_TEXT = 1 << 20;
    public static final int FILE = 0, TEXT = 1, BROWSE = 2, PAIR = 3;
    private static final int TIMEOUT = 30000;
    private static final int APPROVAL_TIMEOUT = 120000;
    private static final int MAX_FAILS = 5;
    private static final int CHUNK = 65536;
    private static final AtomicInteger fails = new AtomicInteger();

    public static void resetFails() { fails.set(0); }

    /** Máy bên kia từ chối: thử lại cũng vô ích. */
    public static class Rejected extends IOException {
        public Rejected(String message) { super(message); }
    }

    /** Một lượt gửi/nhận: để huỷ và đếm số byte đã đi. */
    public static class Job {
        public volatile boolean cancelled;
        public volatile long done, total;
        volatile long moved; // byte thật sự đi qua mạng, dùng để tính tốc độ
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
            moved += bytes;
            skip(bytes);
        }

        /** Phần máy nhận đã có sẵn: tính vào tiến độ, không tính vào tốc độ. */
        void skip(long bytes) {
            done += bytes;
            if (progress != null) progress.run();
        }
    }

    /** Nhóm file gửi cùng một lần bấm, để máy nhận chỉ hỏi một lần. */
    public static class Batch {
        public final byte[] id = Peers.random(16);
        public int count = 1;
        public long total;
    }

    public interface Sink {
        /** Số byte đã nhận được từ lần trước của file có khoá này, 0 nếu chưa có. */
        long partial(String key);
        /** Đường dẫn tương đối đã làm sạch, dùng "/". offset > 0 thì ghi tiếp vào file dở dang. */
        OutputStream open(String path, String key, long offset) throws IOException;
        /** Gọi đúng một lần sau open(). ok: đã đủ; discard: xoá file dở dang (người dùng huỷ). */
        void close(boolean ok, boolean discard) throws IOException;
    }

    /** Thư viện ảnh cho máy đã ghép đôi duyệt. */
    public interface Library {
        byte[] list() throws IOException;
        byte[] thumbnail(String id) throws IOException;
        Source open(String id) throws IOException;
    }

    public static final class Source {
        final String name;
        final long size;
        final InputStream data;

        public Source(String name, long size, InputStream data) {
            this.name = name;
            this.size = size;
            this.data = data;
        }
    }

    /** Quyết định của app máy nhận. */
    public interface Gate {
        boolean approve(Received info);
        /** null = không cho duyệt. */
        Library library();
    }

    public static final class Received {
        public int kind, count;
        public long size, total;
        public String sender, name, batchId, path, text;
    }

    /** Một kết nối phía gửi: đã bắt tay, đã biết máy bên kia là ai. */
    private static final class Link implements Closeable {
        final Socket socket = new Socket();
        final Channel channel;
        final String id, name;
        private final byte[] mine, theirs;
        private final String host;
        private final Peers book;

        Link(String host, int port, Peers book, Job job) throws IOException {
            this.host = host;
            this.book = book;
            boolean ok = false;
            try {
                job.attach(socket);
                socket.connect(new InetSocketAddress(host, port), 5000);
                socket.setSoTimeout(TIMEOUT);
                DataOutputStream out = new DataOutputStream(
                        new BufferedOutputStream(socket.getOutputStream(), CHUNK + 128));
                DataInputStream in = new DataInputStream(socket.getInputStream());
                KeyPair pair = newKey();
                mine = publicKey(pair);
                out.writeBytes("LS04");
                out.write(mine);
                out.flush();
                theirs = read(in, 64);
                channel = new Channel(in, out, agree(pair, theirs), "c2s", "s2c");
                DataInputStream intro = channel.message();
                id = Peers.hex(read(intro, 16));
                name = readString(intro);
                ok = true;
            } finally {
                if (!ok) socket.close();
            }
        }

        /** Gửi phần đầu, trả về số byte máy kia đã có sẵn. */
        long open(int pin, int kind, String path, long size, byte[] transferKey, Batch batch) throws IOException {
            byte[] key = book.key(id);
            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            DataOutputStream head = new DataOutputStream(bytes);
            head.write(Peers.bytes(book.myId));
            writeString(head, book.myName);
            head.writeInt(pin);
            head.write(key == null ? new byte[32] : proof(key, mine, theirs));
            head.writeByte(kind);
            writeString(head, path);
            head.writeLong(size);
            head.write(transferKey == null ? new byte[16] : transferKey);
            head.write(batch.id);
            head.writeInt(batch.count);
            head.writeLong(batch.total);
            channel.send(bytes.toByteArray());

            socket.setSoTimeout(APPROVAL_TIMEOUT); // bên kia có thể đang hỏi người dùng
            DataInputStream reply = channel.message();
            socket.setSoTimeout(TIMEOUT);
            int status = reply.readUnsignedByte(), hasKey = reply.readUnsignedByte();
            if (status == 1) throw new Rejected(pin == 0 ? Lang.t("Nhập PIN của ") + name + Lang.t(" (chỉ cần lần đầu)") : "Sai PIN");
            if (status == 2) throw new Rejected(Lang.t("Máy nhận đã khoá do sai PIN nhiều lần, hãy đổi PIN bên đó"));
            if (status == 3) throw new Rejected(name + Lang.t(" đã từ chối nhận"));
            if (status == 4) throw new Rejected(name + Lang.t(" chưa cho phép việc này"));
            if (status != 0) throw new IOException(Lang.t("Máy nhận trả lời lạ"));
            if (hasKey == 1) book.save(id, name, host, read(reply, 16));
            else book.seen(id, name, host);
            return reply.readLong();
        }

        @Override
        public void close() throws IOException {
            socket.close();
        }
    }

    /** Trả về mã của máy nhận. */
    public static String send(String host, int port, int pin, int kind, String name, InputStream data, long size,
                              byte[] transferKey, Batch batch, Peers book, Job job) throws IOException {
        if (job.cancelled) throw new IOException(Lang.t("Đã huỷ"));
        try (Link link = new Link(host, port, book, job)) {
            long offset = link.open(pin, kind, name, size, transferKey, batch);
            if (kind == PAIR) return link.id;
            if (offset < 0 || offset > size) throw new IOException(Lang.t("Máy nhận trả lời lạ"));
            if (offset > 0) {
                skip(data, offset);
                job.skip(offset);
            }
            byte[] buffer = new byte[CHUNK];
            for (long left = size - offset; left > 0; ) {
                int n = data.read(buffer, 0, (int) Math.min(CHUNK, left));
                if (n < 0) throw new Rejected(Lang.t("File bị thay đổi trong lúc gửi"));
                if (n == 0) continue;
                link.channel.send(buffer, n);
                left -= n;
                job.add(n);
            }
            link.channel.receive();
            return link.id;
        }
    }

    private static void skip(InputStream data, long count) throws IOException {
        while (count > 0) {
            long n = data.skip(count);
            if (n <= 0) {
                if (data.read() < 0) throw new Rejected(Lang.t("File bị thay đổi trong lúc gửi"));
                n = 1;
            }
            count -= n;
        }
    }

    /** Khoá nhận diện file: cùng tên, kích thước, ngày sửa thì coi là cùng một file. */
    public static byte[] transferKey(String name, long size, long modified) throws IOException {
        return Arrays.copyOf(sha((name + "|" + size + "|" + modified).getBytes(StandardCharsets.UTF_8)), 16);
    }

    /** Phục vụ một kết nối đến. File ghi qua sink, văn bản trả về trong text. */
    public static Received receive(Socket socket, int pin, Sink sink, Peers book, Job job, Gate gate) throws IOException {
        try (Socket s = socket) {
            job.attach(s);
            s.setSoTimeout(TIMEOUT);
            DataInputStream in = new DataInputStream(new BufferedInputStream(s.getInputStream(), CHUNK + 128));
            DataOutputStream out = new DataOutputStream(new BufferedOutputStream(s.getOutputStream(), CHUNK + 128));
            String from = s.getInetAddress().getHostAddress();
            if (!"LS04".equals(new String(read(in, 4), StandardCharsets.US_ASCII)))
                throw new IOException(Lang.t("Kết nối lạ hoặc máy gửi khác phiên bản"));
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
            result.kind = head.readUnsignedByte();
            result.name = readString(head);
            result.size = head.readLong();
            byte[] transferKey = read(head, 16);
            result.batchId = id + Peers.hex(read(head, 16));
            result.count = head.readInt();
            result.total = head.readLong();

            byte[] key = book.key(id);
            boolean trusted = key != null && MessageDigest.isEqual(proof(key, theirs, mine), given);
            if (!trusted) {
                if (got == 0) {
                    deny(channel, 1);
                    throw new IOException(result.sender + Lang.t(" chưa được lưu, cần nhập PIN bên máy gửi"));
                }
                if (fails.get() >= MAX_FAILS) {
                    deny(channel, 2);
                    throw new IOException(Lang.t("Đã khoá do sai PIN nhiều lần, hãy đổi PIN"));
                }
                if (got != pin) {
                    fails.incrementAndGet();
                    try { Thread.sleep(1000); } catch (InterruptedException e) { throw new IOException(e); }
                    deny(channel, 1);
                    throw new IOException(Lang.t("Có máy gửi sai PIN"));
                }
            }
            if (result.size < 0 || result.kind > PAIR || (result.kind == TEXT && result.size > MAX_TEXT))
                throw new IOException(Lang.t("Dữ liệu không hợp lệ"));

            Library library = null;
            if (result.kind == BROWSE) {
                // Chỉ máy đã ghép đôi từ trước, biết PIN thôi là chưa đủ
                library = trusted ? gate.library() : null;
                if (library == null) {
                    deny(channel, 4);
                    throw new IOException(result.sender + Lang.t(" muốn duyệt ảnh nhưng chưa được cho phép"));
                }
            } else if (result.kind != PAIR && !gate.approve(result)) {
                deny(channel, 3);
                throw new IOException(Lang.t("Đã từ chối file từ ") + result.sender);
            }

            ByteArrayOutputStream replyBytes = new ByteArrayOutputStream();
            DataOutputStream reply = new DataOutputStream(replyBytes);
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

            job.total = result.size;
            if (result.kind == PAIR || result.kind == BROWSE || result.kind == TEXT) {
                reply.writeLong(0);
                channel.send(replyBytes.toByteArray());
                if (result.kind == PAIR) return result;
                if (result.kind == BROWSE) {
                    serve(channel, library, job);
                    return result;
                }
                ByteArrayOutputStream text = new ByteArrayOutputStream();
                pull(channel, text, result.size, job);
                result.text = new String(text.toByteArray(), StandardCharsets.UTF_8);
            } else {
                result.path = safePath(result.name);
                String identity = Peers.hex(sha(senderId, transferKey)).substring(0, 24);
                long offset = sink.partial(identity);
                if (offset < 0 || offset > result.size) offset = 0;
                OutputStream file = sink.open(result.path, identity, offset);
                boolean ok = false;
                try {
                    try (OutputStream f = file) {
                        reply.writeLong(offset);
                        channel.send(replyBytes.toByteArray());
                        job.skip(offset);
                        pull(channel, f, result.size - offset, job);
                    }
                    ok = true;
                } finally {
                    sink.close(ok, job.cancelled);
                }
            }
            channel.send(new byte[]{0});
            return result;
        }
    }

    private static void deny(Channel channel, int status) throws IOException {
        channel.send(new byte[]{(byte) status, 0, 0, 0, 0, 0, 0, 0, 0, 0});
    }

    /** Trả lời các yêu cầu duyệt ảnh cho tới khi bên kia đóng kết nối. */
    private static void serve(Channel channel, Library library, Job job) throws IOException {
        while (true) {
            byte[] request;
            try {
                request = channel.receive();
            } catch (IOException closed) {
                return;
            }
            if (request.length == 0) return;
            char op = (char) request[0];
            String argument = new String(request, 1, request.length - 1, StandardCharsets.UTF_8);
            String name = "";
            long size;
            InputStream data;
            try {
                if (op == 'G') {
                    Source source = library.open(argument);
                    name = source.name;
                    size = source.size;
                    data = source.data;
                } else {
                    byte[] content = op == 'L' ? library.list() : library.thumbnail(argument);
                    size = content.length;
                    data = new ByteArrayInputStream(content);
                }
            } catch (IOException | RuntimeException e) {
                answer(channel, 0, 0, Lang.t("Không đọc được: ") + e.getMessage());
                continue;
            }
            try (InputStream in = data) {
                answer(channel, 1, size, name);
                byte[] buffer = new byte[CHUNK];
                for (long left = size; left > 0; ) {
                    int n = in.read(buffer, 0, (int) Math.min(CHUNK, left));
                    if (n < 0) throw new IOException(Lang.t("File bị thay đổi"));
                    if (n == 0) continue;
                    channel.send(buffer, n);
                    left -= n;
                }
            }
        }
    }

    private static void answer(Channel channel, int ok, long size, String name) throws IOException {
        ByteArrayOutputStream bytes = new ByteArrayOutputStream();
        DataOutputStream head = new DataOutputStream(bytes);
        head.write(ok);
        head.writeLong(size);
        writeString(head, name);
        channel.send(bytes.toByteArray());
    }

    private static void pull(Channel channel, OutputStream to, long size, Job job) throws IOException {
        for (long left = size; left > 0; ) {
            byte[] data = channel.receive();
            if (data.length == 0 || data.length > left) throw new IOException(Lang.t("Dữ liệu không hợp lệ"));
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
            if (length < 32 || length > MAX_TEXT + 64) throw new IOException(Lang.t("Dữ liệu không hợp lệ"));
            byte[] body = read(in, length);
            byte[] given = read(in, 32);
            if (!MessageDigest.isEqual(mac(receiveMac, got++, body), given))
                throw new IOException(Lang.t("Dữ liệu bị sửa trên đường truyền"));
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
