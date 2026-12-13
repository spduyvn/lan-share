using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

// Giao thức (big-endian), mỗi kết nối một file:
//   "LS01" | int32 PIN | uint16 độ dài tên | tên UTF-8 | int64 kích thước
//   <- 1 byte: 0 = gửi đi, 1 = sai PIN, 2 = bị khoá
//   dữ liệu file
//   <- 1 byte: 0 = đã lưu
public static class Proto
{
    public const int TcpPort = 45454;
    public const int UdpPort = 45455;
    const int Timeout = 30000;
    const int MaxFails = 5;
    static int fails;

    public static void ResetFails() { fails = 0; }

    public static void Send(string host, int port, int pin, string path, Action<int> progress)
    {
        using (var file = File.OpenRead(path))
        using (var client = new TcpClient())
        {
            var connect = client.BeginConnect(host, port, null, null);
            if (!connect.AsyncWaitHandle.WaitOne(5000)) throw new IOException("Không kết nối được tới " + host);
            client.EndConnect(connect);
            client.SendTimeout = client.ReceiveTimeout = Timeout;
            var net = client.GetStream();

            var name = Encoding.UTF8.GetBytes(Path.GetFileName(path));
            var head = new MemoryStream();
            head.Write(Encoding.ASCII.GetBytes("LS01"), 0, 4);
            WriteBE(head, pin, 4);
            WriteBE(head, name.Length, 2);
            head.Write(name, 0, name.Length);
            WriteBE(head, file.Length, 8);
            net.Write(head.GetBuffer(), 0, (int)head.Length);

            Check(net.ReadByte());
            Copy(file, net, file.Length, progress);
            Check(net.ReadByte());
        }
    }

    static void Check(int status)
    {
        if (status == 1) throw new IOException("Sai PIN");
        if (status == 2) throw new IOException("Máy nhận đã khoá do sai PIN nhiều lần, hãy mở lại app bên đó");
        if (status != 0) throw new IOException("Máy nhận ngắt kết nối");
    }

    // Nhận một file vào thư mục dir, trả về đường dẫn đã lưu.
    public static string Receive(TcpClient client, int pin, string dir, Action<int> progress)
    {
        using (client)
        {
            client.SendTimeout = client.ReceiveTimeout = Timeout;
            var net = client.GetStream();
            if (Encoding.ASCII.GetString(ReadFully(net, 4)) != "LS01") throw new IOException("Kết nối lạ");
            int got = (int)ReadBE(net, 4);
            int nameLength = (int)ReadBE(net, 2);
            var name = Encoding.UTF8.GetString(ReadFully(net, nameLength));
            long size = ReadBE(net, 8);

            if (fails >= MaxFails) { net.WriteByte(2); throw new IOException("Đã khoá do sai PIN nhiều lần, hãy mở lại app"); }
            if (got != pin)
            {
                System.Threading.Interlocked.Increment(ref fails);
                System.Threading.Thread.Sleep(1000);
                net.WriteByte(1);
                throw new IOException("Có máy gửi sai PIN");
            }
            if (size < 0) throw new IOException("Kích thước không hợp lệ");

            Directory.CreateDirectory(dir);
            var part = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".part");
            try
            {
                string saved;
                using (var file = File.Create(part))
                {
                    net.WriteByte(0);
                    Copy(net, file, size, progress);
                }
                lock (typeof(Proto))
                {
                    saved = FreePath(dir, SafeName(name));
                    File.Move(part, saved);
                }
                net.WriteByte(0);
                return saved;
            }
            finally { if (File.Exists(part)) File.Delete(part); }
        }
    }

    public static string SafeName(string name)
    {
        name = name.Substring(name.LastIndexOfAny(new[] { '/', '\\' }) + 1);
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.TrimEnd('.', ' ');
        if (name.Length > 150) name = name.Substring(name.Length - 150);
        if (name.Length == 0) return "file";
        var stem = name.Split('.')[0].ToUpperInvariant();
        if (System.Text.RegularExpressions.Regex.IsMatch(stem, "^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$")) name = "_" + name;
        return name;
    }

    static string FreePath(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        for (int i = 1; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + " (" + i + ")" + Path.GetExtension(name));
        return path;
    }

    static void Copy(Stream from, Stream to, long size, Action<int> progress)
    {
        var buffer = new byte[65536];
        long done = 0;
        int last = -1;
        while (done < size)
        {
            int n = from.Read(buffer, 0, (int)Math.Min(buffer.Length, size - done));
            if (n <= 0) throw new IOException("Đứt kết nối giữa chừng");
            to.Write(buffer, 0, n);
            done += n;
            int percent = (int)(done * 100 / size);
            if (percent != last && progress != null) progress(last = percent);
        }
    }

    static void WriteBE(Stream s, long value, int bytes)
    {
        for (int i = bytes - 1; i >= 0; i--) s.WriteByte((byte)(value >> (8 * i)));
    }

    static long ReadBE(Stream s, int bytes)
    {
        long value = 0;
        foreach (var b in ReadFully(s, bytes)) value = (value << 8) | b;
        return value;
    }

    static byte[] ReadFully(Stream s, int count)
    {
        var data = new byte[count];
        for (int done = 0; done < count; )
        {
            int n = s.Read(data, done, count - done);
            if (n <= 0) throw new IOException("Đứt kết nối");
            done += n;
        }
        return data;
    }
}
