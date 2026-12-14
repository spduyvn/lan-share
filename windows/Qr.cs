using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;

// Bộ tạo mã QR tối giản: chế độ byte, mức sửa lỗi L, phiên bản 1-5 (tối đa 106 byte, một khối), mặt nạ 0.
static class Qr
{
    static readonly int[] DataWords = { 19, 34, 55, 80, 108 }, EccWords = { 7, 10, 15, 20, 26 };

    public static bool[,] Encode(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        int version = 0;
        while (version < 5 && bytes.Length + 2 > DataWords[version]) version++;
        if (version == 5) throw new ArgumentException(L.T("Nội dung quá dài cho mã QR"));
        int count = DataWords[version], size = 21 + 4 * version;

        var bits = new List<bool>();
        Append(bits, 4, 4);             // chế độ byte
        Append(bits, bytes.Length, 8);
        foreach (var b in bytes) Append(bits, b, 8);
        Append(bits, 0, Math.Min(4, count * 8 - bits.Count));
        while (bits.Count % 8 != 0) bits.Add(false);
        for (int pad = 236; bits.Count < count * 8; pad ^= 236 ^ 17) Append(bits, pad, 8);
        var data = new byte[count];
        for (int i = 0; i < bits.Count; i++) if (bits[i]) data[i / 8] |= (byte)(128 >> (i % 8));

        var all = new List<byte>(data);
        all.AddRange(ReedSolomon(data, EccWords[version]));

        var dark = new bool[size, size];     // [x, y]
        var fixedModule = new bool[size, size];
        Action<int, int, bool> set = (x, y, value) => { dark[x, y] = value; fixedModule[x, y] = true; };

        for (int i = 0; i < size; i++) { set(6, i, i % 2 == 0); set(i, 6, i % 2 == 0); }
        foreach (var corner in new[] { new Point(3, 3), new Point(size - 4, 3), new Point(3, size - 4) })
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int x = corner.X + dx, y = corner.Y + dy, ring = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    if (x >= 0 && x < size && y >= 0 && y < size) set(x, y, ring != 2 && ring != 4);
                }
        if (version > 0)
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    set(size - 7 + dx, size - 7 + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);

        const int format = 0x77C4; // mức L, mặt nạ 0
        Func<int, bool> bit = i => ((format >> i) & 1) != 0;
        for (int i = 0; i <= 5; i++) set(8, i, bit(i));
        set(8, 7, bit(6)); set(8, 8, bit(7)); set(7, 8, bit(8));
        for (int i = 9; i < 15; i++) set(14 - i, 8, bit(i));
        for (int i = 0; i < 8; i++) set(size - 1 - i, 8, bit(i));
        for (int i = 8; i < 15; i++) set(8, size - 15 + i, bit(i));
        set(8, size - 8, true);

        // Rải dữ liệu theo từng cặp cột, ngoằn ngoèo từ phải sang, rồi áp mặt nạ
        int index = 0;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int step = 0; step < size; step++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? size - 1 - step : step;
                    if (fixedModule[x, y]) continue;
                    bool value = index < all.Count * 8 && (all[index / 8] & (128 >> (index % 8))) != 0;
                    index++;
                    dark[x, y] = value ^ ((x + y) % 2 == 0);
                }
        }
        return dark;
    }

    public static Bitmap Draw(string text, int pixels)
    {
        var dark = Encode(text);
        int size = dark.GetLength(0), scale = Math.Max(1, pixels / (size + 8));
        var image = new Bitmap((size + 8) * scale, (size + 8) * scale);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.White);
            for (int x = 0; x < size; x++)
                for (int y = 0; y < size; y++)
                    if (dark[x, y]) g.FillRectangle(Brushes.Black, (x + 4) * scale, (y + 4) * scale, scale, scale);
        }
        return image;
    }

    static void Append(List<bool> bits, int value, int length)
    {
        for (int i = length - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
    }

    // Nhân trong trường GF(256), đa thức 0x11D
    static int Multiply(int a, int b)
    {
        int result = 0;
        for (int i = 7; i >= 0; i--)
        {
            result = (result << 1) ^ ((result >> 7) * 0x11D);
            result ^= ((b >> i) & 1) * a;
        }
        return result & 255;
    }

    static byte[] ReedSolomon(byte[] data, int length)
    {
        var divisor = new int[length];
        divisor[length - 1] = 1;
        for (int i = 0, root = 1; i < length; i++, root = Multiply(root, 2))
            for (int j = 0; j < length; j++)
            {
                divisor[j] = Multiply(divisor[j], root);
                if (j + 1 < length) divisor[j] ^= divisor[j + 1];
            }
        var remainder = new byte[length];
        foreach (var b in data)
        {
            int factor = b ^ remainder[0];
            Array.Copy(remainder, 1, remainder, 0, length - 1);
            remainder[length - 1] = 0;
            for (int i = 0; i < length; i++) remainder[i] ^= (byte)Multiply(divisor[i], factor);
        }
        return remainder;
    }
}
