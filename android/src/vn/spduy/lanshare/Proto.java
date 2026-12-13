package vn.spduy.lanshare;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.atomic.AtomicInteger;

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
                            Progress progress) throws IOException {
        try (Socket socket = new Socket()) {
            socket.connect(new InetSocketAddress(host, port), 5000);
            socket.setSoTimeout(TIMEOUT);
            DataOutputStream out = new DataOutputStream(socket.getOutputStream());
            InputStream in = socket.getInputStream();
            byte[] utf = name.getBytes(StandardCharsets.UTF_8);
            out.writeBytes("LS01");
            out.writeInt(pin);
            out.writeShort(utf.length);
            out.write(utf);
            out.writeLong(size);
            out.flush();
            check(in.read());
            copy(file, out, size, progress);
            out.flush();
            check(in.read());
        }
    }

    private static void check(int status) throws IOException {
        if (status == 1) throw new IOException("Sai PIN");
        if (status == 2) throw new IOException("Máy nhận đã khoá do sai PIN nhiều lần, hãy mở lại app bên đó");
        if (status != 0) throw new IOException("Máy nhận ngắt kết nối");
    }

    /** Nhận một file, trả về tên file. */
    public static String receive(Socket socket, int pin, Sink sink, Progress progress) throws IOException {
        try (Socket s = socket) {
            s.setSoTimeout(TIMEOUT);
            DataInputStream in = new DataInputStream(s.getInputStream());
            OutputStream out = s.getOutputStream();
            byte[] magic = new byte[4];
            in.readFully(magic);
            if (!"LS01".equals(new String(magic, StandardCharsets.US_ASCII))) throw new IOException("Kết nối lạ");
            int got = in.readInt();
            byte[] utf = new byte[in.readUnsignedShort()];
            in.readFully(utf);
            String name = safeName(new String(utf, StandardCharsets.UTF_8));
            long size = in.readLong();

            if (fails.get() >= MAX_FAILS) {
                out.write(2);
                throw new IOException("Đã khoá do sai PIN nhiều lần, hãy mở lại app");
            }
            if (got != pin) {
                fails.incrementAndGet();
                try { Thread.sleep(1000); } catch (InterruptedException e) { throw new IOException(e); }
                out.write(1);
                throw new IOException("Có máy gửi sai PIN");
            }
            if (size < 0) throw new IOException("Kích thước không hợp lệ");

            OutputStream file = sink.open(name);
            boolean ok = false;
            try {
                try (OutputStream f = file) {
                    out.write(0);
                    copy(in, f, size, progress);
                }
                ok = true;
            } finally {
                sink.close(ok);
            }
            out.write(0);
            return name;
        }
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
