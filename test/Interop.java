import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import vn.spduy.lanshare.Peers;
import vn.spduy.lanshare.Proto;

/** Chạy Proto.java của Android trên máy tính để thử với Proto.cs. */
public class Interop {
    public static void main(String[] args) throws Exception {
        String mode = args[0];
        int port = Integer.parseInt(args[1]), pin = Integer.parseInt(args[2]);
        Path path = Paths.get(args[3]);
        Peers book = new Peers(new File(args[4]), "Java thử");
        Proto.Job job = new Proto.Job();
        // Chữ có dấu viết thẳng trong code: Java trên Windows đọc tham số dòng lệnh sai mã
        String name = "Thư mục/../ảnh thử.bin";

        if (mode.equals("send") || mode.equals("text") || mode.equals("pair") || mode.equals("broken")) {
            if (mode.equals("pair")) {
                Proto.send("127.0.0.1", port, pin, Proto.PAIR, "", null, 0, null, new Proto.Batch(), book, job);
                return;
            }
            if (mode.equals("text")) {
                byte[] text = "Xin chào https://example.com".getBytes(StandardCharsets.UTF_8);
                Proto.send("127.0.0.1", port, pin, Proto.TEXT, "", new ByteArrayInputStream(text), text.length, null,
                        new Proto.Batch(), book, job);
                return;
            }
            long size = Files.size(path);
            InputStream data = Files.newInputStream(path);
            if (mode.equals("broken")) { // giả đứt mạng giữa chừng
                data = new FilterInputStream(data) {
                    long left = 2_000_000;

                    public int read(byte[] b, int off, int len) throws IOException {
                        if (left <= 0) throw new IOException("đứt giả");
                        int n = super.read(b, off, (int) Math.min(len, left));
                        left -= n;
                        return n;
                    }
                };
            }
            try (InputStream in = data) {
                Proto.send("127.0.0.1", port, pin, Proto.FILE, name, in, size,
                        Proto.transferKey(name, size, 1), new Proto.Batch(), book, job);
            }
            return;
        }

        // receive: nhận một kết nối; refuse: từ chối; library: cho duyệt, path là file mẫu
        try (ServerSocket server = new ServerSocket(port, 1, InetAddress.getLoopbackAddress())) {
            System.out.println("ready");
            Proto.Received got = Proto.receive(server.accept(), pin, new Proto.Sink() {
                Path part, target;

                public long partial(String key) {
                    File file = path.resolve("~" + key + ".part").toFile();
                    return file.length();
                }

                public OutputStream open(String relative, String key, long offset) throws IOException {
                    part = path.resolve("~" + key + ".part");
                    target = path.resolve(relative);
                    Files.createDirectories(target.getParent());
                    return new FileOutputStream(part.toFile(), offset > 0);
                }

                public void close(boolean ok, boolean discard) throws IOException {
                    if (ok) Files.move(part, target);
                    else if (discard) Files.delete(part);
                }
            }, book, job, new Proto.Gate() {
                public boolean approve(Proto.Received info) {
                    return !mode.equals("refuse");
                }

                public Proto.Library library() {
                    if (!mode.equals("library")) return null;
                    return new Proto.Library() {
                        public byte[] list() {
                            return "i1\t0\t3\t100\tảnh một.jpg".getBytes(StandardCharsets.UTF_8);
                        }

                        public byte[] thumbnail(String id) {
                            return new byte[]{1, 2, 3};
                        }

                        public Proto.Source open(String id) throws IOException {
                            return new Proto.Source("ảnh một.jpg", Files.size(path), Files.newInputStream(path));
                        }
                    };
                }
            });
            if (got.text != null) Files.write(path.resolve("text.txt"), got.text.getBytes(StandardCharsets.UTF_8));
        }
    }
}
