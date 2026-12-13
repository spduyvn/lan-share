using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Giao thức LS03, mỗi kết nối một mục (file hoặc đoạn văn bản). "chuỗi" = uint16 độ dài + UTF-8.
//   -> "LS03" | khoá công khai ECDH P-256 (X|Y, 64 byte)
//   <- khoá công khai ECDH (64 byte)
// Từ đây mọi thứ đi trong khung mã hoá AES-256-CBC + HMAC-SHA256:
//   <- mã máy nhận (16) | chuỗi tên
//   -> mã máy gửi (16) | chuỗi tên | int32 PIN (0 = không có) | HMAC(khoá ghép đôi, băm hai khoá công khai) (32)
//      | byte loại (0 file, 1 văn bản) | chuỗi đường dẫn tương đối | int64 kích thước
//   <- byte trạng thái (0 gửi đi, 1 cần/sai PIN, 2 bị khoá) | byte có khoá mới | [khoá 16]
//   -> dữ liệu, chia nhiều khung
//   <- byte 0 = đã lưu

// Một lượt gửi/nhận: để huỷ và đếm số byte đã đi
public class Job
{
    public volatile bool Cancelled;
    public long Done, Total;
    TcpClient current;
    public Action Progress;

    public void Attach(TcpClient client)
    {
        current = client;
        if (Cancelled) client.Close();
    }

    public void Cancel()
    {
        Cancelled = true;
        var client = current;
        if (client != null) client.Close();
    }

    public void Add(long bytes)
    {
        Done += bytes;
        if (Progress != null) Progress();
    }
}

public class Received
{
    public string Sender, Path, Text;
}

public static class Proto
{
    public const int TcpPort = 45454;
    public const int UdpPort = 45455;
    public const int MaxText = 1 << 20;
    const int Timeout = 30000;
    const int MaxFails = 5;
    const int Chunk = 65536;
    static int fails;

    public static void ResetFails() { fails = 0; }

    // Trả về mã của máy nhận
    public static string Send(string host, int port, int pin, byte kind, string name, Stream data, long size,
        Peers book, Job job)
    {
        if (job.Cancelled) throw new IOException("Đã huỷ");
        using (var client = new TcpClient())
        {
            job.Attach(client);
            var connect = client.BeginConnect(host, port, null, null);
            if (!connect.AsyncWaitHandle.WaitOne(5000)) throw new IOException("Không kết nối được tới " + host);
            client.EndConnect(connect);
            client.SendTimeout = client.ReceiveTimeout = Timeout;
            var net = client.GetStream();

            using (var ecdh = NewKey())
            {
                var mine = PublicKey(ecdh);
                var hello = new MemoryStream();
                hello.Write(Encoding.ASCII.GetBytes("LS03"), 0, 4);
                hello.Write(mine, 0, 64);
                net.Write(hello.ToArray(), 0, (int)hello.Length);
                var theirs = ReadFully(net, 64);
                var channel = new Channel(net, Agree(ecdh, theirs), "c2s", "s2c");

                var intro = new MemoryStream(channel.Receive());
                var id = Peers.Hex(ReadFully(intro, 16));
                var peer = ReadString(intro);
                var key = book.Key(id);
                var myId = Peers.Bytes(book.MyId);

                var head = new MemoryStream();
                head.Write(myId, 0, 16);
                WriteString(head, book.MyName);
                WriteBE(head, pin, 4);
                head.Write(key == null ? new byte[32] : Proof(key, mine, theirs), 0, 32);
                head.WriteByte(kind);
                WriteString(head, name);
                WriteBE(head, size, 8);
                channel.Send(head.ToArray());

                var reply = channel.Receive();
                if (reply[0] == 1) throw new IOException(pin == 0 ? "Nhập PIN của " + peer + " (chỉ cần lần đầu)" : "Sai PIN");
                if (reply[0] == 2) throw new IOException("Máy nhận đã khoá do sai PIN nhiều lần, hãy đổi PIN bên đó");
                if (reply[1] == 1) book.Save(id, peer, host, reply.Skip(2).Take(16).ToArray());
                else book.Seen(id, peer, host);

                var buffer = new byte[Chunk];
                for (long left = size; left > 0; )
                {
                    int n = data.Read(buffer, 0, (int)Math.Min(Chunk, left));
                    if (n <= 0) throw new IOException("File bị thay đổi trong lúc gửi");
                    channel.Send(buffer, n);
                    left -= n;
                    job.Add(n);
                }
                channel.Receive();
                return id;
            }
        }
    }

    // Nhận một mục. File được lưu vào dir (giữ cấu trúc thư mục), văn bản trả về trong Text.
    public static Received Receive(TcpClient client, int pin, string dir, Peers book, Job job)
    {
        using (client)
        {
            job.Attach(client);
            client.SendTimeout = client.ReceiveTimeout = Timeout;
            var net = client.GetStream();
            var from = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
            if (Encoding.ASCII.GetString(ReadFully(net, 4)) != "LS03") throw new IOException("Kết nối lạ hoặc máy gửi dùng bản cũ");
            var theirs = ReadFully(net, 64);

            using (var ecdh = NewKey())
            {
                var mine = PublicKey(ecdh);
                net.Write(mine, 0, 64);
                var channel = new Channel(net, Agree(ecdh, theirs), "s2c", "c2s");

                var intro = new MemoryStream();
                intro.Write(Peers.Bytes(book.MyId), 0, 16);
                WriteString(intro, book.MyName);
                channel.Send(intro.ToArray());

                var head = new MemoryStream(channel.Receive());
                var senderId = ReadFully(head, 16);
                var id = Peers.Hex(senderId);
                var result = new Received { Sender = ReadString(head) };
                int got = (int)ReadBE(head, 4);
                var proof = ReadFully(head, 32);
                int kind = head.ReadByte();
                var name = ReadString(head);
                long size = ReadBE(head, 8);

                var key = book.Key(id);
                bool trusted = key != null && Proof(key, theirs, mine).SequenceEqual(proof);
                if (!trusted)
                {
                    if (got == 0) { channel.Send(new byte[] { 1, 0 }); throw new IOException(result.Sender + " chưa được lưu, cần nhập PIN bên máy gửi"); }
                    if (fails >= MaxFails) { channel.Send(new byte[] { 2, 0 }); throw new IOException("Đã khoá do sai PIN nhiều lần, hãy đổi PIN"); }
                    if (got != pin)
                    {
                        System.Threading.Interlocked.Increment(ref fails);
                        System.Threading.Thread.Sleep(1000);
                        channel.Send(new byte[] { 1, 0 });
                        throw new IOException("Có máy gửi sai PIN");
                    }
                }
                if (size < 0 || kind > 1 || (kind == 1 && size > MaxText)) throw new IOException("Dữ liệu không hợp lệ");
                job.Total = size;

                var reply = new MemoryStream();
                reply.WriteByte(0);
                if (trusted)
                {
                    book.Seen(id, result.Sender, from);
                    reply.WriteByte(0);
                }
                else
                {
                    var fresh = Peers.Random(16);
                    book.Save(id, result.Sender, from, fresh);
                    reply.WriteByte(1);
                    reply.Write(fresh, 0, 16);
                }

                if (kind == 1)
                {
                    channel.Send(reply.ToArray());
                    var text = new MemoryStream();
                    Pull(channel, text, size, job);
                    result.Text = Encoding.UTF8.GetString(text.ToArray());
                }
                else result.Path = SaveFile(channel, reply.ToArray(), dir, name, size, job);
                channel.Send(new byte[] { 0 });
                return result;
            }
        }
    }

    static string SaveFile(Channel channel, byte[] reply, string dir, string name, long size, Job job)
    {
        var relative = SafePath(name);
        var folder = Path.Combine(dir, Path.GetDirectoryName(relative));
        Directory.CreateDirectory(folder);
        var part = Path.Combine(folder, Guid.NewGuid().ToString("N").Substring(0, 8) + ".part");
        try
        {
            using (var file = File.Create(part))
            {
                channel.Send(reply);
                Pull(channel, file, size, job);
            }
            lock (typeof(Proto))
            {
                var saved = FreePath(folder, Path.GetFileName(relative));
                File.Move(part, saved);
                return saved;
            }
        }
        finally { if (File.Exists(part)) File.Delete(part); }
    }

    static void Pull(Channel channel, Stream to, long size, Job job)
    {
        for (long left = size; left > 0; )
        {
            var data = channel.Receive();
            if (data.Length == 0 || data.Length > left) throw new IOException("Dữ liệu không hợp lệ");
            to.Write(data, 0, data.Length);
            left -= data.Length;
            job.Add(data.Length);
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
        if (Regex.IsMatch(stem, "^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$")) name = "_" + name;
        return name;
    }

    // Đường dẫn tương đối an toàn: bỏ "..", ổ đĩa, ký tự lạ; tối đa 16 cấp
    public static string SafePath(string path)
    {
        var parts = path.Split('/', '\\').Where(p => p != "" && p != "." && p != "..").Select(p => SafeName(p)).ToList();
        if (parts.Count == 0) return "file";
        return Path.Combine(parts.Skip(Math.Max(0, parts.Count - 16)).ToArray());
    }

    static string FreePath(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        for (int i = 1; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + " (" + i + ")" + Path.GetExtension(name));
        return path;
    }

    // ----- Mã hoá -----

    static ECDiffieHellmanCng NewKey()
    {
        return new ECDiffieHellmanCng(256)
        {
            KeyDerivationFunction = ECDiffieHellmanKeyDerivationFunction.Hash,
            HashAlgorithm = CngAlgorithm.Sha256
        };
    }

    // Blob của Windows là 8 byte đầu + X + Y
    static byte[] PublicKey(ECDiffieHellmanCng ecdh) { return ecdh.PublicKey.ToByteArray().Skip(8).ToArray(); }

    static byte[] Agree(ECDiffieHellmanCng ecdh, byte[] theirs)
    {
        var blob = new byte[] { 0x45, 0x43, 0x4B, 0x31, 32, 0, 0, 0 }.Concat(theirs).ToArray();
        using (var key = CngKey.Import(blob, CngKeyBlobFormat.EccPublicBlob)) return ecdh.DeriveKeyMaterial(key);
    }

    static byte[] Sha(params byte[][] parts)
    {
        using (var sha = SHA256.Create()) return sha.ComputeHash(parts.SelectMany(p => p).ToArray());
    }

    static byte[] Proof(byte[] key, byte[] clientKey, byte[] serverKey)
    {
        using (var hmac = new HMACSHA256(key)) return hmac.ComputeHash(Sha(clientKey, serverKey));
    }

    // Khung: int32 độ dài | IV 16 | bản mã | HMAC 32 (tính cả số thứ tự khung)
    class Channel
    {
        readonly Stream net;
        readonly Aes send = new AesCryptoServiceProvider(), receive = new AesCryptoServiceProvider();
        readonly HMACSHA256 sendMac, receiveMac;
        long sent, got;

        public Channel(Stream net, byte[] secret, string outgoing, string incoming)
        {
            this.net = net;
            send.Key = Sha(secret, Encoding.ASCII.GetBytes(outgoing + "-enc"));
            receive.Key = Sha(secret, Encoding.ASCII.GetBytes(incoming + "-enc"));
            sendMac = new HMACSHA256(Sha(secret, Encoding.ASCII.GetBytes(outgoing + "-mac")));
            receiveMac = new HMACSHA256(Sha(secret, Encoding.ASCII.GetBytes(incoming + "-mac")));
        }

        static byte[] Mac(HMACSHA256 hmac, long sequence, byte[] body)
        {
            var head = new MemoryStream();
            WriteBE(head, sequence, 8);
            WriteBE(head, body.Length, 4);
            hmac.Initialize();
            hmac.TransformBlock(head.ToArray(), 0, 12, null, 0);
            hmac.TransformFinalBlock(body, 0, body.Length);
            return hmac.Hash;
        }

        public void Send(byte[] data) { Send(data, data.Length); }

        public void Send(byte[] data, int count)
        {
            send.GenerateIV();
            byte[] cipher;
            using (var encrypt = send.CreateEncryptor()) cipher = encrypt.TransformFinalBlock(data, 0, count);
            var body = send.IV.Concat(cipher).ToArray();
            var frame = new MemoryStream(body.Length + 36);
            WriteBE(frame, body.Length, 4);
            frame.Write(body, 0, body.Length);
            frame.Write(Mac(sendMac, sent++, body), 0, 32);
            net.Write(frame.GetBuffer(), 0, (int)frame.Length);
        }

        public byte[] Receive()
        {
            long length = ReadBE(net, 4);
            if (length < 32 || length > MaxText + 64) throw new IOException("Dữ liệu không hợp lệ");
            var body = ReadFully(net, (int)length);
            var mac = ReadFully(net, 32);
            if (!Mac(receiveMac, got++, body).SequenceEqual(mac)) throw new IOException("Dữ liệu bị sửa trên đường truyền");
            receive.IV = body.Take(16).ToArray();
            using (var decrypt = receive.CreateDecryptor()) return decrypt.TransformFinalBlock(body, 16, body.Length - 16);
        }
    }

    static void WriteString(Stream s, string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        WriteBE(s, data.Length, 2);
        s.Write(data, 0, data.Length);
    }

    static string ReadString(Stream s) { return Encoding.UTF8.GetString(ReadFully(s, (int)ReadBE(s, 2))); }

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
