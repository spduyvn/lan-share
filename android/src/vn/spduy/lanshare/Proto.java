package vn.spduy.lanshare;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.util.concurrent.atomic.AtomicInteger;
import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

/** Cùng giao thức với windows/Proto.cs. Chỉ dùng Java thuần để test được trên máy tính. */
public final class Proto {
    public static final int TCP_PORT = 45454;
    public static final int UDP_PORT = 45455;
    private static final int TIMEOUT = 30000;
    private static final int MAX_FAILS = 5;
    private static final AtomicInteger fails = new AtomicInteger();

    public static void resetFails() { fails.set(0); }

    public interface Progress { void at(int percent); }

    public interface Sink {
        OutputStream open(String name) throws IOException;
        /** Gọi đúng một lần sau open(); ok = false thì xoá file dở dang. */
        void close(boolean ok) throws IOException;
    }

    public static void send(String host, int port, int pin, String name, long size, InputStream file,
                            Peers book, Progress progress) throws IOException {
        try (Socket socket = new Socket()) {
            socket.connect(new InetSocketAddress(host, port), 5000);
            socket.setSoTimeout(TIMEOUT);
            DataOutputStream out = new DataOutputStream(socket.getOutputStream());
            DataInputStream in = new DataInputStream(socket.getInputStream());
            byte[] myId = Peers.bytes(book.myId);
            out.writeBytes("LS02");
            out.write(myId);
            writeString(out, book.myName);
            out.flush();

            byte[] nonce = read(in, 16);
            String id = Peers.hex(read(in, 16));
            String peer = readString(in);
            byte[] key = book.key(id);

            out.writeInt(pin);
            out.write(key == null ? new byte[32] : proof(key, nonce, myId));
            writeString(out, name);
            out.writeLong(size);
            out.flush();

            int status = in.read();
            if (status == 1) throw new IOException(pin == 0 ? "Nhập PIN của " + peer + " (chỉ cần lần đầu)" : "Sai PIN");
            check(status);
            if (in.read() == 1) book.save(id, peer, host, read(in, 16));
            else book.seen(id, peer, host);
            copy(file, out, size, progress);
            out.flush();
            check(in.read());
        }
    }

    private static void check(int status) throws IOException {
        if (status == 2) throw new IOException("Máy nhận đã khoá do sai PIN nhiều lần, hãy đổi PIN hoặc mở lại app bên đó");
        if (status != 0) throw new IOException("Máy nhận ngắt kết nối (hai bên cần cùng bản LanShare)");
    }

    private static byte[] proof(byte[] key, byte[] nonce, byte[] senderId) throws IOException {
        try {
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(key, "HmacSHA256"));
            mac.update(nonce);
            return mac.doFinal(senderId);
        } catch (GeneralSecurityException e) {
            throw new IOException(e);
        }
    }

    /** Nhận một file, trả về tên file. */
    public static String receive(Socket socket, int pin, Sink sink, Peers book, Progress progress) throws IOException {
        try (Socket s = socket) {
            s.setSoTimeout(TIMEOUT);
            DataInputStream in = new DataInputStream(s.getInputStream());
            DataOutputStream out = new DataOutputStream(s.getOutputStream());
            String from = s.getInetAddress().getHostAddress();
            if (!"LS02".equals(new String(read(in, 4), StandardCharsets.US_ASCII)))
                throw new IOException("Kết nối lạ hoặc máy gửi dùng bản cũ");
            byte[] senderId = read(in, 16);
            String sender = readString(in);
            String id = Peers.hex(senderId);

            byte[] nonce = Peers.random(16);
            out.write(nonce);
            out.write(Peers.bytes(book.myId));
            writeString(out, book.myName);
            out.flush();

            int got = in.readInt();
            byte[] given = read(in, 32);
            String name = safeName(readString(in));
            long size = in.readLong();

            byte[] key = book.key(id);
            boolean trusted = key != null && MessageDigest.isEqual(proof(key, nonce, senderId), given);
            if (!trusted) {
                if (got == 0) {
                    out.write(1);
                    throw new IOException(sender + " chưa được lưu, cần nhập PIN bên máy gửi");
                }
                if (fails.get() >= MAX_FAILS) {
                    out.write(2);
                    throw new IOException("Đã khoá do sai PIN nhiều lần, hãy đổi PIN");
                }
                if (got != pin) {
                    fails.incrementAndGet();
                    try { Thread.sleep(1000); } catch (InterruptedException e) { throw new IOException(e); }
                    out.write(1);
                    throw new IOException("Có máy gửi sai PIN");
                }
            }
            if (size < 0) throw new IOException("Kích thước không hợp lệ");

            OutputStream file = sink.open(name);
            boolean ok = false;
            try {
                try (OutputStream f = file) {
                    out.write(0);
                    if (trusted) {
                        book.seen(id, sender, from);
                        out.write(0);
                    } else {
                        byte[] fresh = Peers.random(16);
                        book.save(id, sender, from, fresh);
                        out.write(1);
                        out.write(fresh);
                    }
                    out.flush();
                    copy(in, f, size, progress);
                }
                ok = true;
            } finally {
                sink.close(ok);
            }
            out.write(0);
            out.flush();
            return name;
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

    public static String safeName(String name) {
        name = name.substring(Math.max(name.lastIndexOf('/'), name.lastIndexOf('\\')) + 1);
        name = name.replaceAll("[\\x00-\\x1f:*?\"<>|]", "_");
        if (name.length() > 100) name = name.substring(name.length() - 100);
        return name.isEmpty() || name.equals(".") || name.equals("..") ? "file" : name;
    }

    private static void copy(InputStream from, OutputStream to, long size, Progress progress) throws IOException {
        byte[] buffer = new byte[65536];
        long done = 0;
        int last = -1;
        while (done < size) {
            int n = from.read(buffer, 0, (int) Math.min(buffer.length, size - done));
            if (n < 0) throw new IOException("Đứt kết nối giữa chừng");
            to.write(buffer, 0, n);
            done += n;
            int percent = (int) (done * 100 / size);
            if (percent != last && progress != null) progress.at(last = percent);
        }
    }
}
