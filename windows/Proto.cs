using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

// Giao thức (big-endian), mỗi kết nối một file. "chuỗi" = uint16 độ dài + UTF-8.
//   -> "LS02" | 16 byte mã máy gửi | chuỗi tên máy gửi
//   <- 16 byte ngẫu nhiên | 16 byte mã máy nhận | chuỗi tên máy nhận
//   -> int32 PIN (0 = không có) | 32 byte HMAC-SHA256(khoá ghép đôi, ngẫu nhiên + mã máy gửi), 0 nếu chưa ghép
//      | chuỗi tên file | int64 kích thước
//   <- 1 byte: 0 = gửi đi, 1 = cần/sai PIN, 2 = bị khoá
//      nếu 0: 1 byte có khoá mới hay không, rồi 16 byte khoá (khi vừa ghép bằng PIN)
//   -> dữ liệu file
//   <- 1 byte: 0 = đã lưu
public static class Proto
{
    public const int TcpPort = 45454;
    public const int UdpPort = 45455;
    const int Timeout = 30000;
    const int MaxFails = 5;
    static int fails;

    public static void ResetFails() { fails = 0; }

    public static void Send(string host, int port, int pin, string path, Peers book, Action<int> progress)
    {
        using (var file = File.OpenRead(path))
        using (var client = new TcpClient())
        {
            var connect = client.BeginConnect(host, port, null, null);
            if (!connect.AsyncWaitHandle.WaitOne(5000)) throw new IOException("Không kết nối được tới " + host);
            client.EndConnect(connect);
            client.SendTimeout = client.ReceiveTimeout = Timeout;
            var net = client.GetStream();
            var myId = Peers.Bytes(book.MyId);

            var hello = new MemoryStream();
            hello.Write(Encoding.ASCII.GetBytes("LS02"), 0, 4);
            hello.Write(myId, 0, 16);
            WriteString(hello, book.MyName);
            net.Write(hello.GetBuffer(), 0, (int)hello.Length);

            var nonce = ReadFully(net, 16);
            var id = Peers.Hex(ReadFully(net, 16));
            var name = ReadString(net);
            var key = book.Key(id);

            var head = new MemoryStream();
            WriteBE(head, pin, 4);
            head.Write(key == null ? new byte[32] : Proof(key, nonce, myId), 0, 32);
            WriteString(head, Path.GetFileName(path));
            WriteBE(head, file.Length, 8);
            net.Write(head.GetBuffer(), 0, (int)head.Length);

            int status = net.ReadByte();
            if (status == 1) throw new IOException(pin == 0 ? "Nhập PIN của " + name + " (chỉ cần lần đầu)" : "Sai PIN");
            Check(status);
            if (net.ReadByte() == 1) book.Save(id, name, host, ReadFully(net, 16));
            else book.Seen(id, name, host);
            Copy(file, net, file.Length, progress);
            Check(net.ReadByte());
        }
    }

    static void Check(int status)
    {
        if (status == 2) throw new IOException("Máy nhận đã khoá do sai PIN nhiều lần, hãy đổi PIN hoặc mở lại app bên đó");
        if (status != 0) throw new IOException("Máy nhận ngắt kết nối (hai bên cần cùng bản LanShare)");
    }

    static byte[] Proof(byte[] key, byte[] nonce, byte[] senderId)
    {
        var data = new byte[32];
        nonce.CopyTo(data, 0);
        senderId.CopyTo(data, 16);
        using (var hmac = new System.Security.Cryptography.HMACSHA256(key)) return hmac.ComputeHash(data);
    }

    // Nhận một file vào thư mục dir, trả về đường dẫn đã lưu.
    public static string Receive(TcpClient client, int pin, string dir, Peers book, Action<int> progress)
    {
        using (client)
        {
            client.SendTimeout = client.ReceiveTimeout = Timeout;
            var net = client.GetStream();
            var from = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
            if (Encoding.ASCII.GetString(ReadFully(net, 4)) != "LS02") throw new IOException("Kết nối lạ hoặc máy gửi dùng bản cũ");
            var senderId = ReadFully(net, 16);
            var sender = ReadString(net);
            var id = Peers.Hex(senderId);

            var nonce = Peers.Random(16);
            var hello = new MemoryStream();
            hello.Write(nonce, 0, 16);
            hello.Write(Peers.Bytes(book.MyId), 0, 16);
            WriteString(hello, book.MyName);
            net.Write(hello.GetBuffer(), 0, (int)hello.Length);

            int got = (int)ReadBE(net, 4);
            var proof = ReadFully(net, 32);
            var name = ReadString(net);
            long size = ReadBE(net, 8);

            var key = book.Key(id);
            bool trusted = key != null && Proof(key, nonce, senderId).SequenceEqual(proof);
            if (!trusted)
            {
                if (got == 0) { net.WriteByte(1); throw new IOException(sender + " chưa được lưu, cần nhập PIN bên máy gửi"); }
                if (fails >= MaxFails) { net.WriteByte(2); throw new IOException("Đã khoá do sai PIN nhiều lần, hãy đổi PIN"); }
                if (got != pin)
                {
                    System.Threading.Interlocked.Increment(ref fails);
                    System.Threading.Thread.Sleep(1000);
                    net.WriteByte(1);
                    throw new IOException("Có máy gửi sai PIN");
                }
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
                    if (trusted)
                    {
                        book.Seen(id, sender, from);
                        net.WriteByte(0);
                    }
                    else
                    {
                        var fresh = Peers.Random(16);
                        book.Save(id, sender, from, fresh);
                        net.WriteByte(1);
                        net.Write(fresh, 0, 16);
                    }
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

    static void WriteString(Stream s, string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        WriteBE(s, data.Length, 2);
        s.Write(data, 0, data.Length);
    }

    static string ReadString(Stream s) { return Encoding.UTF8.GetString(ReadFully(s, (int)ReadBE(s, 2))); }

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
