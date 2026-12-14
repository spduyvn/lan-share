import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import vn.spduy.lanshare.QrReader;

/** Chạy QrReader trên các ảnh do qr-images.py tạo. */
public class QrTest {
    public static void main(String[] args) throws Exception {
        int ok = 0, total = 0, wrong = 0;
        long time = 0;
        for (String line : Files.readAllLines(Paths.get(args[0]), StandardCharsets.UTF_8)) {
            String[] part = line.split("\t");
            byte[] gray = Files.readAllBytes(Paths.get(part[0]));
            long start = System.nanoTime();
            String got = QrReader.decode(gray, 1280, 720);
            time += System.nanoTime() - start;
            total++;
            if (part[1].equals(got)) ok++;
            else {
                if (got != null) wrong++;
                System.out.println("trượt: " + Paths.get(part[0]).getFileName());
            }
        }
        // Ảnh không có mã không được ra kết quả
        byte[] empty = new byte[1280 * 720];
        new java.util.Random(1).nextBytes(empty);
        if (QrReader.decode(empty, 1280, 720) != null) wrong++;
        System.out.printf("doc dung %d/%d, sai %d, trung binh %d ms%n", ok, total, wrong, time / total / 1000000);
    }
}
