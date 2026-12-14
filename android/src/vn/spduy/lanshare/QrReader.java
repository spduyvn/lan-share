package vn.spduy.lanshare;

import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

/**
 * Đọc mã QR từ ảnh xám, đủ cho mã ghép đôi do windows/Qr.cs tạo: chế độ byte, mức L, phiên bản 1-5,
 * mặt nạ 0. Mã khác loại thì không qua được bước kiểm tra Reed-Solomon và bị bỏ qua.
 * Chỉ dùng Java thuần để thử được trên máy tính.
 */
public final class QrReader {
    private static final int[] DATA = {19, 34, 55, 80, 108}, ECC = {7, 10, 15, 20, 26};
    private static final int[] EXP = new int[512], LOG = new int[256];

    static {
        for (int i = 0, p = 1; i < 255; i++) {
            EXP[i] = EXP[i + 255] = p;
            LOG[p] = i;
            p <<= 1;
            if (p > 255) p ^= 0x11D;
        }
    }

    /** Một ô định vị tìm được: tâm, cỡ một ô vuông nhỏ, số dòng quét trúng. */
    private static final class Finder {
        double x, y, module;
        int hits = 1;
    }

    private final boolean[] dark;
    private final int width, height;

    private QrReader(byte[] gray, int width, int height) {
        this.width = width;
        this.height = height;
        dark = threshold(gray, width, height);
    }

    /** gray: mỗi điểm một byte độ sáng, theo từng dòng (đúng như mặt phẳng Y của camera). Trả về null nếu không đọc được. */
    public static String decode(byte[] gray, int width, int height) {
        return new QrReader(gray, width, height).read();
    }

    /** So mỗi điểm với độ sáng trung bình vùng quanh nó, để chịu được ánh sáng không đều. */
    private static boolean[] threshold(byte[] gray, int width, int height) {
        long[] sum = new long[(width + 1) * (height + 1)];
        for (int y = 0; y < height; y++) {
            long row = 0;
            for (int x = 0; x < width; x++) {
                row += gray[y * width + x] & 255;
                sum[(y + 1) * (width + 1) + x + 1] = sum[y * (width + 1) + x + 1] + row;
            }
        }
        boolean[] out = new boolean[width * height];
        int half = Math.max(8, Math.min(width, height) / 10);
        for (int y = 0; y < height; y++) {
            int top = Math.max(0, y - half), bottom = Math.min(height, y + half + 1);
            for (int x = 0; x < width; x++) {
                int left = Math.max(0, x - half), right = Math.min(width, x + half + 1);
                long total = sum[bottom * (width + 1) + right] - sum[top * (width + 1) + right]
                        - sum[bottom * (width + 1) + left] + sum[top * (width + 1) + left];
                long area = (long) (bottom - top) * (right - left);
                out[y * width + x] = (gray[y * width + x] & 255) * area < total * 92 / 100;
            }
        }
        return out;
    }

    private boolean at(int x, int y) {
        return x >= 0 && y >= 0 && x < width && y < height && dark[y * width + x];
    }

    // ----- Tìm ba ô định vị (tỉ lệ đen trắng 1:1:3:1:1) -----

    private static boolean ratio(int[] run) {
        int total = run[0] + run[1] + run[2] + run[3] + run[4];
        if (total < 7) return false;
        double module = total / 7.0, slack = module * 0.75;
        return Math.abs(run[0] - module) < slack && Math.abs(run[1] - module) < slack
                && Math.abs(run[2] - 3 * module) < 2 * slack && Math.abs(run[3] - module) < slack
                && Math.abs(run[4] - module) < slack;
    }

    /** Đi từ tâm sang hai phía theo (dx, dy); trả về {độ lệch tâm, cỡ ô} hoặc null. */
    private double[] cross(int x, int y, int dx, int dy, int limit) {
        if (!at(x, y)) return null;
        int[] run = new int[5];
        int back = 0, forward = 0;
        for (int side = -1; side <= 1; side += 2) {
            int step = side < 0 ? 0 : 1;
            for (int part = 2; part >= 0 && part <= 4; part += side) {
                boolean wanted = part != 1 && part != 3;
                while (step <= limit && at(x + side * step * dx, y + side * step * dy) == wanted
                        && x + side * step * dx >= 0 && x + side * step * dx < width
                        && y + side * step * dy >= 0 && y + side * step * dy < height) {
                    run[part]++;
                    step++;
                }
                if (part == 2) {
                    if (side < 0) back = run[2];
                    else forward = run[2] - back;
                }
            }
        }
        if (!ratio(run)) return null;
        double total = run[0] + run[1] + run[2] + run[3] + run[4];
        return new double[]{(forward - (back - 1)) / 2.0, total / 7};
    }

    private List<Finder> finders() {
        List<Finder> found = new ArrayList<>();
        int[] run = new int[5];
        for (int y = 0; y < height; y += 2) {
            int state = 0;
            java.util.Arrays.fill(run, 0);
            for (int x = 0; x <= width; x++) {
                boolean black = x < width && dark[y * width + x];
                if (black == (state % 2 == 0)) {
                    run[state]++;
                    continue;
                }
                if (state == 0 && run[0] == 0) continue; // chưa gặp điểm đen đầu tiên
                if (state < 4) {
                    run[++state]++;
                    continue;
                }
                if (ratio(run)) check(found, x - run[4] - run[3] - run[2] / 2 - 1, y);
                run[0] = run[2];
                run[1] = run[3];
                run[2] = run[4];
                run[3] = 1;
                run[4] = 0;
                state = 3;
            }
        }
        return found;
    }

    private void check(List<Finder> found, int x, int y) {
        int limit = Math.max(width, height) / 2;
        double[] vertical = cross(x, y, 0, 1, limit);
        if (vertical == null) return;
        int cy = (int) Math.round(y + vertical[0]);
        double[] horizontal = cross(x, cy, 1, 0, limit);
        if (horizontal == null) return;
        double cx = x + horizontal[0], module = (horizontal[1] + vertical[1]) / 2;
        for (Finder f : found) {
            if (Math.hypot(f.x - cx, f.y - cy) < f.module * 2) {
                f.x = (f.x * f.hits + cx) / (f.hits + 1);
                f.y = (f.y * f.hits + cy) / (f.hits + 1);
                f.module = (f.module * f.hits + module) / (f.hits + 1);
                f.hits++;
                return;
            }
        }
        Finder f = new Finder();
        f.x = cx;
        f.y = cy;
        f.module = module;
        found.add(f);
    }

    // ----- Đọc -----

    private String read() {
        List<Finder> found = finders();
        found.sort((a, b) -> b.hits - a.hits);
        int n = Math.min(found.size(), 6);
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
                for (int k = j + 1; k < n; k++) {
                    String text = attempt(found.get(i), found.get(j), found.get(k));
                    if (text != null) return text;
                }
        return null;
    }

    private static double distance(Finder a, Finder b) {
        return Math.hypot(a.x - b.x, a.y - b.y);
    }

    private String attempt(Finder a, Finder b, Finder c) {
        // Góc trên trái là đỉnh đối diện cạnh dài nhất
        double ab = distance(a, b), bc = distance(b, c), ca = distance(c, a);
        Finder corner = a, right = b, down = c;
        if (ca >= ab && ca >= bc) {
            corner = b;
            right = a;
            down = c;
        } else if (ab >= bc && ab >= ca) {
            corner = c;
            right = a;
            down = b;
        }
        // Trục y của ảnh hướng xuống: phải -> dưới là chiều dương
        if ((right.x - corner.x) * (down.y - corner.y) - (right.y - corner.y) * (down.x - corner.x) < 0) {
            Finder swap = right;
            right = down;
            down = swap;
        }
        double module = (a.module + b.module + c.module) / 3;
        double span = (distance(corner, right) + distance(corner, down)) / 2 / module + 7;
        int guess = (int) Math.round((span - 21) / 4);
        // Mã bị xoay thì cỡ ô đo theo hàng ngang lớn hơn thật, nên thử cả các phiên bản xa hơn
        for (int away = 0; away <= 4; away++) {
            for (int version : away == 0 ? new int[]{guess} : new int[]{guess + away, guess - away}) {
                if (version < 0 || version > 4) continue;
                String text = sample(corner, right, down, version);
                if (text != null) return text;
            }
        }
        return null;
    }

    private String sample(Finder corner, Finder right, Finder down, int version) {
        int size = 21 + 4 * version;
        double far = size - 3.5, span = size - 7;
        // Vector một ô theo hai trục
        double ux = (right.x - corner.x) / span, uy = (right.y - corner.y) / span;
        double vx = (down.x - corner.x) / span, vy = (down.y - corner.y) / span;
        double[] from = {3.5, 3.5, far, 3.5, 3.5, far, far, far};
        double[] to = {corner.x, corner.y, right.x, right.y, down.x, down.y,
                right.x + down.x - corner.x, right.y + down.y - corner.y};
        List<double[]> transforms = new ArrayList<>();
        if (version > 0) {
            // Ô căn chỉnh góc dưới phải giúp bù độ nghiêng của máy ảnh
            double offset = size - 6.5 - 3.5;
            double[] align = alignment(corner.x + (ux + vx) * offset, corner.y + (uy + vy) * offset, ux, uy, vx, vy);
            if (align != null) {
                double[] from4 = from.clone(), to4 = to.clone();
                from4[6] = from4[7] = size - 6.5;
                to4[6] = align[0];
                to4[7] = align[1];
                transforms.add(homography(from4, to4));
            }
        }
        transforms.add(homography(from, to));
        for (double[] h : transforms) {
            if (h == null) continue;
            boolean[][] modules = new boolean[size][size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++) {
                    int black = 0;
                    for (double[] o : new double[][]{{0, 0}, {-.2, -.2}, {.2, -.2}, {-.2, .2}, {.2, .2}}) {
                        double[] p = map(h, x + .5 + o[0], y + .5 + o[1]);
                        if (at((int) p[0], (int) p[1])) black++;
                    }
                    modules[x][y] = black >= 3;
                }
            String text = bits(modules, version);
            if (text != null) return text;
        }
        return null;
    }

    private double[] alignment(double ex, double ey, double ux, double uy, double vx, double vy) {
        int radius = (int) (4 * Math.hypot(ux, uy)) + 2;
        int best = 21;
        double sx = 0, sy = 0;
        int count = 0;
        for (int y = (int) ey - radius; y <= ey + radius; y++)
            for (int x = (int) ex - radius; x <= ex + radius; x++) {
                if (!at(x, y)) continue;
                int score = 0;
                for (int j = -2; j <= 2; j++)
                    for (int i = -2; i <= 2; i++) {
                        boolean wanted = Math.max(Math.abs(i), Math.abs(j)) != 1;
                        if (at((int) (x + i * ux + j * vx), (int) (y + i * uy + j * vy)) == wanted) score++;
                    }
                if (score > best) {
                    best = score;
                    sx = sy = 0;
                    count = 0;
                }
                if (score == best && score > 21) {
                    sx += x;
                    sy += y;
                    count++;
                }
            }
        return count == 0 ? null : new double[]{sx / count + .5, sy / count + .5};
    }

    /** Phép biến đổi phối cảnh đưa 4 điểm (toạ độ ô) tới 4 điểm trên ảnh: giải hệ 8 ẩn. */
    private static double[] homography(double[] from, double[] to) {
        double[][] m = new double[8][9];
        for (int i = 0; i < 4; i++) {
            double x = from[2 * i], y = from[2 * i + 1], u = to[2 * i], v = to[2 * i + 1];
            m[2 * i] = new double[]{x, y, 1, 0, 0, 0, -u * x, -u * y, u};
            m[2 * i + 1] = new double[]{0, 0, 0, x, y, 1, -v * x, -v * y, v};
        }
        for (int col = 0; col < 8; col++) {
            int pivot = col;
            for (int row = col + 1; row < 8; row++)
                if (Math.abs(m[row][col]) > Math.abs(m[pivot][col])) pivot = row;
            if (Math.abs(m[pivot][col]) < 1e-9) return null;
            double[] swap = m[col];
            m[col] = m[pivot];
            m[pivot] = swap;
            for (int row = 0; row < 8; row++) {
                if (row == col) continue;
                double factor = m[row][col] / m[col][col];
                for (int k = col; k < 9; k++) m[row][k] -= factor * m[col][k];
            }
        }
        double[] h = new double[8];
        for (int i = 0; i < 8; i++) h[i] = m[i][8] / m[i][i];
        return h;
    }

    private static double[] map(double[] h, double x, double y) {
        double w = h[6] * x + h[7] * y + 1;
        return new double[]{(h[0] * x + h[1] * y + h[2]) / w, (h[3] * x + h[4] * y + h[5]) / w};
    }

    /** Đọc các bit theo đường ngoằn ngoèo, sửa lỗi, giải nội dung. */
    private String bits(boolean[][] modules, int version) {
        int size = modules.length, total = DATA[version] + ECC[version];
        int[] words = new int[total];
        int index = 0;
        for (int right = size - 1; right >= 1; right -= 2) {
            if (right == 6) right = 5;
            for (int step = 0; step < size; step++)
                for (int j = 0; j < 2; j++) {
                    int x = right - j;
                    int y = ((right + 1) & 2) == 0 ? size - 1 - step : step;
                    if (fixed(x, y, size, version)) continue;
                    boolean value = modules[x][y] ^ ((x + y) % 2 == 0);
                    if (value && index < total * 8) words[index / 8] |= 128 >> (index % 8);
                    index++;
                }
        }
        if (!correct(words, ECC[version])) return null;
        // 4 bit chế độ (0100 = byte), 8 bit độ dài, rồi dữ liệu
        if (words[0] >> 4 != 4) return null;
        int length = ((words[0] & 15) << 4) | (words[1] >> 4);
        if (length + 2 > DATA[version]) return null;
        byte[] out = new byte[length];
        for (int i = 0; i < length; i++) out[i] = (byte) (((words[i + 1] & 15) << 4) | (words[i + 2] >> 4));
        return new String(out, StandardCharsets.UTF_8);
    }

    private static boolean fixed(int x, int y, int size, int version) {
        if (x == 6 || y == 6) return true;
        if ((x < 9 && y < 9) || (x >= size - 8 && y < 9) || (x < 9 && y >= size - 8)) return true;
        return version > 0 && Math.abs(x - (size - 7)) <= 2 && Math.abs(y - (size - 7)) <= 2;
    }

    // ----- Reed-Solomon -----

    private static int multiply(int a, int b) {
        return a == 0 || b == 0 ? 0 : EXP[LOG[a] + LOG[b]];
    }

    private static int[] syndromes(int[] words, int count) {
        int[] s = new int[count];
        for (int i = 0; i < count; i++)
            for (int word : words) s[i] = multiply(s[i], EXP[i]) ^ word;
        return s;
    }

    private static boolean zero(int[] values) {
        for (int v : values)
            if (v != 0) return false;
        return true;
    }

    /** Sửa tại chỗ tối đa ecc/2 từ mã sai (Berlekamp-Massey, Chien, Forney). */
    private static boolean correct(int[] words, int ecc) {
        int[] s = syndromes(words, ecc);
        if (zero(s)) return true;
        int[] locator = new int[ecc + 1], previous = new int[ecc + 1];
        locator[0] = previous[0] = 1;
        int errors = 0, shift = 1, last = 1;
        for (int n = 0; n < ecc; n++) {
            int delta = s[n];
            for (int i = 1; i <= errors; i++) delta ^= multiply(locator[i], s[n - i]);
            if (delta == 0) {
                shift++;
                continue;
            }
            int[] before = locator.clone();
            int factor = EXP[LOG[delta] + 255 - LOG[last]];
            for (int i = 0; i + shift <= ecc; i++) locator[i + shift] ^= multiply(factor, previous[i]);
            if (2 * errors <= n) {
                errors = n + 1 - errors;
                previous = before;
                last = delta;
                shift = 1;
            } else shift++;
        }
        if (2 * errors > ecc) return false;
        int[] omega = new int[ecc];
        for (int i = 0; i < ecc; i++)
            for (int j = 0; j <= i; j++) omega[i] ^= multiply(s[i - j], locator[j]);
        int found = 0;
        for (int degree = 0; degree < words.length; degree++) {
            int inverse = EXP[(255 - degree) % 255];
            int value = 0, top = 0, slope = 0, power = 1;
            for (int i = 0; i <= errors; i++) {
                value ^= multiply(locator[i], power);
                if (i % 2 == 0 && i + 1 <= errors) slope ^= multiply(locator[i + 1], power);
                power = multiply(power, inverse);
            }
            if (value != 0) continue;
            for (int i = ecc - 1; i >= 0; i--) top = multiply(top, inverse) ^ omega[i];
            if (slope == 0) return false;
            int magnitude = multiply(EXP[degree % 255], EXP[LOG[top == 0 ? 1 : top] + 255 - LOG[slope]]);
            if (top != 0) words[words.length - 1 - degree] ^= magnitude;
            found++;
        }
        return found == errors && zero(syndromes(words, ecc));
    }
}
