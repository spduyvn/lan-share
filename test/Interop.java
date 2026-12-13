import java.io.*;
import java.net.*;
import java.nio.file.*;
import vn.spduy.lanshare.Peers;
import vn.spduy.lanshare.Proto;

/** Chạy Proto.java của Android trên máy tính để thử với Proto.cs. */
public class Interop {
    public static void main(String[] args) throws Exception {
        Peers book = new Peers(new File(args[4]), "Java thử");
        if (args[0].equals("send")) { // send <port> <pin> <file> <sổ thiết bị>
            Path file = Paths.get(args[3]);
            try (InputStream in = Files.newInputStream(file)) {
                // Tên có dấu viết thẳng trong code: Java trên Windows đọc tham số dòng lệnh sai mã
                Proto.send("127.0.0.1", Integer.parseInt(args[1]), Integer.parseInt(args[2]),
                        "ảnh thử.bin", Files.size(file), in, book, null);
            }
            return;
        }
        // receive <port> <pin> <dir> <sổ thiết bị>
        try (ServerSocket server = new ServerSocket(Integer.parseInt(args[1]), 1, InetAddress.getLoopbackAddress())) {
            System.out.println("ready");
            Proto.receive(server.accept(), Integer.parseInt(args[2]), new Proto.Sink() {
                Path path;
                public OutputStream open(String name) throws IOException {
                    path = Paths.get(args[3], name);
                    return Files.newOutputStream(path);
                }
                public void close(boolean ok) throws IOException {
                    if (!ok) Files.delete(path);
                }
            }, book, null);
        }
    }
}
