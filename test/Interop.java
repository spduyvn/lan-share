import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import vn.spduy.lanshare.Peers;
import vn.spduy.lanshare.Proto;

/** Chạy Proto.java của Android trên máy tính để thử với Proto.cs. */
public class Interop {
    public static void main(String[] args) throws Exception {
        Peers book = new Peers(new File(args[4]), "Java thử");
        Proto.Job job = new Proto.Job();
        if (args[0].equals("send")) { // send <port> <pin> <file> <sổ thiết bị> [text]
            int port = Integer.parseInt(args[1]), pin = Integer.parseInt(args[2]);
            // Chữ có dấu viết thẳng trong code: Java trên Windows đọc tham số dòng lệnh sai mã
            if (args.length > 5) {
                byte[] text = "Xin chào https://example.com".getBytes(StandardCharsets.UTF_8);
                Proto.send("127.0.0.1", port, pin, 1, "", new ByteArrayInputStream(text), text.length, book, job);
                return;
            }
            Path file = Paths.get(args[3]);
            try (InputStream in = Files.newInputStream(file)) {
                Proto.send("127.0.0.1", port, pin, 0, "Thư mục/../ảnh thử.bin", in, Files.size(file), book, job);
            }
            return;
        }
        // receive <port> <pin> <dir> <sổ thiết bị>
        try (ServerSocket server = new ServerSocket(Integer.parseInt(args[1]), 1, InetAddress.getLoopbackAddress())) {
            System.out.println("ready");
            Proto.Received got = Proto.receive(server.accept(), Integer.parseInt(args[2]), new Proto.Sink() {
                Path path;
                public OutputStream open(String name) throws IOException {
                    path = Paths.get(args[3], name);
                    Files.createDirectories(path.getParent());
                    return Files.newOutputStream(path);
                }
                public void close(boolean ok) throws IOException {
                    if (!ok) Files.delete(path);
                }
            }, book, job);
            if (got.text != null) Files.write(Paths.get(args[3], "text.txt"), got.text.getBytes(StandardCharsets.UTF_8));
        }
    }
}
