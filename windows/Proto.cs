using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Giao thức LS04, mỗi kết nối một việc. "chuỗi" = uint16 độ dài + UTF-8.
//   -> "LS04" | khoá công khai ECDH P-256 (X|Y, 64 byte)
//   <- khoá công khai ECDH (64 byte)
// Từ đây mọi thứ đi trong khung mã hoá AES-256-CBC + HMAC-SHA256:
//   <- mã máy nhận (16) | chuỗi tên
//   -> mã máy gửi (16) | chuỗi tên | int32 PIN (0 = không có) | HMAC(khoá ghép đôi, băm hai khoá công khai) (32)
//      | byte loại (0 file, 1 văn bản, 2 duyệt ảnh, 3 ghép đôi) | chuỗi đường dẫn tương đối | int64 kích thước
//      | khoá nhận diện file để gửi tiếp (16) | mã đợt gửi (16) | int32 số mục của đợt | int64 tổng byte của đợt
//   <- byte trạng thái (0 đồng ý, 1 cần/sai PIN, 2 bị khoá, 3 từ chối, 4 không cho phép)
//      | byte có khoá mới | [khoá 16] | int64 số byte đã có sẵn
//   -> dữ liệu từ vị trí đó, chia nhiều khung
//   <- byte 0 = đã lưu
// Duyệt ảnh (chỉ máy đã ghép đôi): sau trả lời, lặp:  -> byte lệnh 'L' danh sách, 'T' ảnh nhỏ, 'G' file gốc | tham số
//   <- byte 1 thành công | int64 kích thước | chuỗi tên (hoặc lỗi), rồi các khung dữ liệu

// Máy bên kia từ chối: thử lại cũng vô ích
public class Rejected : IOException
{
    public Rejected(string message) : base(message) { }
}

// Một lượt gửi/nhận: để huỷ và đếm số byte đã đi
public class Job
{
    public volatile bool Cancelled;
    public long Done, Total;
    public long Moved; // byte thật sự đi qua mạng, dùng để tính tốc độ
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
        Moved += bytes;
        Skip(bytes);
    }

    // Phần máy nhận đã có sẵn: tính vào tiến độ, không tính vào tốc độ
    public void Skip(long bytes)
    {
        Done += bytes;
        if (Progress != null) Progress();
    }
}

// Nhóm file gửi cùng một lần bấm, để máy nhận chỉ hỏi một lần
public class Batch
{
    public byte[] Id = Peers.Random(16);
    public int Count = 1;
    public long Total;
}

public class Received
{
    public int Kind, Count;
    public long Size, Total;
    public string Sender, Name, BatchId, Path, Text;
}

public static class Proto
{
    public const int TcpPort = 45454;
    public const int UdpPort = 45455;
    public const int MaxText = 1 << 20;
    public const int File = 0, Text = 1, Browse = 2, Pair = 3;
    const int Timeout = 30000;
    const int ApprovalTimeout = 120000;
    const int MaxFails = 5;
    const int Chunk = 65536;
    static int fails;

    public static void ResetFails() { fails = 0; }

    // Một kết nối phía gửi: đã bắt tay, đã biết máy bên kia là ai
    class Link : IDisposable
    {
        public readonly TcpClient Client = new TcpClient();
        public Channel Channel;
        public string Id, Name;
        byte[] mine, theirs;
        readonly string host;
        readonly Peers book;

        public Link(string host, int port, Peers book, Job job)
        {
            this.host = host;
            this.book = book;
            try
            {
                job.Attach(Client);
                var connect = Client.BeginConnect(host, port, null, null);
                if (!connect.AsyncWaitHandle.WaitOne(5000)) throw new IOException(L.T("Không kết nối được tới ") + host);
                Client.EndConnect(connect);
                Client.SendTimeout = Client.ReceiveTimeout = Timeout;
                var net = Client.GetStream();
                using (var ecdh = NewKey())
                {
                    mine = PublicKey(ecdh);
                    var hello = new MemoryStream();
                    hello.Write(Encoding.ASCII.GetBytes("LS04"), 0, 4);
                    hello.Write(mine, 0, 64);
                    net.Write(hello.ToArray(), 0, (int)hello.Length);
                    theirs = ReadFully(net, 64);
                    Channel = new Channel(net, Agree(ecdh, theirs), "c2s", "s2c");
                }
                var intro = new MemoryStream(Channel.Receive());
                Id = Peers.Hex(ReadFully(intro, 16));
                Name = ReadString(intro);
            }
            catch (Exception)
            {
                Client.Close();
                throw;
            }
        }

        // Gửi phần đầu, trả về số byte máy kia đã có sẵn
        public long Open(int pin, int kind, string path, long size, byte[] transferKey, Batch batch)
        {
            var key = book.Key(Id);
            var head = new MemoryStream();
            head.Write(Peers.Bytes(book.MyId), 0, 16);
            WriteString(head, book.MyName);
            WriteBE(head, pin, 4);
            head.Write(key == null ? new byte[32] : Proof(key, mine, theirs), 0, 32);
            head.WriteByte((byte)kind);
            WriteString(head, path);
            WriteBE(head, size, 8);
            head.Write(transferKey ?? new byte[16], 0, 16);
            head.Write(batch.Id, 0, 16);
            WriteBE(head, batch.Count, 4);
            WriteBE(head, batch.Total, 8);
            Channel.Send(head.ToArray());

            Client.ReceiveTimeout = ApprovalTimeout; // bên kia có thể đang hỏi người dùng
            var reply = new MemoryStream(Channel.Receive());
            Client.ReceiveTimeout = Timeout;
            int status = reply.ReadByte(), hasKey = reply.ReadByte();
            if (status == 1) throw new Rejected(pin == 0 ? L.T("Nhập PIN của ") + Name + L.T(" (chỉ cần lần đầu)") : "Sai PIN");
            if (status == 2) throw new Rejected(L.T("Máy nhận đã khoá do sai PIN nhiều lần, hãy đổi PIN bên đó"));
            if (status == 3) throw new Rejected(Name + L.T(" đã từ chối nhận"));
            if (status == 4) throw new Rejected(Name + L.T(" chưa cho phép việc này"));
            if (status != 0) throw new IOException(L.T("Máy nhận trả lời lạ"));
            if (hasKey == 1) book.Save(Id, Name, host, ReadFully(reply, 16));
            else book.Seen(Id, Name, host);
            return ReadBE(reply, 8);
        }

        public void Dispose() { Client.Close(); }
    }

    // Trả về mã của máy nhận. data phải tua được (Seek) để gửi tiếp.
    public static string Send(string host, int port, int pin, int kind, string name, Stream data, long size,
        byte[] transferKey, Batch batch, Peers book, Job job)
    {
        if (job.Cancelled) throw new IOException(L.T("Đã huỷ"));
        using (var link = new Link(host, port, book, job))
        {
            long offset = link.Open(pin, kind, name, size, transferKey, batch);
            if (kind == Pair) return link.Id;
            if (offset < 0 || offset > size) throw new IOException(L.T("Máy nhận trả lời lạ"));
            if (offset > 0)
            {
                data.Position = offset;
                job.Skip(offset);
            }
            var buffer = new byte[Chunk];
            for (long left = size - offset; left > 0; )
            {
                int n = data.Read(buffer, 0, (int)Math.Min(Chunk, left));
                if (n <= 0) throw new Rejected(L.T("File bị thay đổi trong lúc gửi"));
                link.Channel.Send(buffer, n);
                left -= n;
                job.Add(n);
            }
            link.Channel.Receive();
            return link.Id;
        }
    }

    // Phiên duyệt ảnh trên máy đã ghép đôi
    public class BrowseSession : IDisposable
    {
        readonly Link link;

        public BrowseSession(string host, int port, Peers book, Job job)
        {
            link = new Link(host, port, book, job);
            try { link.Open(0, Browse, "", 0, null, new Batch()); }
            catch (Exception) { link.Dispose(); throw; }
        }

        // Ghi kết quả vào to, trả về tên
        public string Request(char op, string argument, Stream to, Job job)
        {
            link.Channel.Send(new[] { (byte)op }.Concat(Encoding.UTF8.GetBytes(argument)).ToArray());
            var head = new MemoryStream(link.Channel.Receive());
            int ok = head.ReadByte();
            long size = ReadBE(head, 8);
            var name = ReadString(head);
            if (ok != 1) throw new Rejected(name);
            if (job != null) job.Total = job.Done + size;
            Pull(link.Channel, to, size, job);
            return name;
        }

        public void Dispose() { link.Dispose(); }
    }

    // Phục vụ một kết nối đến. File được lưu vào dir (giữ cấu trúc thư mục), văn bản trả về trong Text.
    // approve = null nghĩa là nhận luôn.
    public static Received Receive(TcpClient client, int pin, string dir, Peers book, Job job, Func<Received, bool> approve)
    {
        using (client)
        {
            job.Attach(client);
            client.SendTimeout = client.ReceiveTimeout = Timeout;
            var net = client.GetStream();
            var from = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
            if (Encoding.ASCII.GetString(ReadFully(net, 4)) != "LS04") throw new IOException(L.T("Kết nối lạ hoặc máy gửi khác phiên bản"));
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
                result.Kind = head.ReadByte();
                result.Name = ReadString(head);
                result.Size = ReadBE(head, 8);
                var transferKey = ReadFully(head, 16);
                result.BatchId = id + Peers.Hex(ReadFully(head, 16));
                result.Count = (int)ReadBE(head, 4);
                result.Total = ReadBE(head, 8);

                var key = book.Key(id);
                bool trusted = key != null && Proof(key, theirs, mine).SequenceEqual(proof);
                if (!trusted)
                {
                    if (got == 0) { Deny(channel, 1); throw new IOException(result.Sender + L.T(" chưa được lưu, cần nhập PIN bên máy gửi")); }
                    if (fails >= MaxFails) { Deny(channel, 2); throw new IOException(L.T("Đã khoá do sai PIN nhiều lần, hãy đổi PIN")); }
                    if (got != pin)
                    {
                        System.Threading.Interlocked.Increment(ref fails);
                        System.Threading.Thread.Sleep(1000);
                        Deny(channel, 1);
                        throw new IOException(L.T("Có máy gửi sai PIN"));
                    }
                }
                if (result.Kind == Browse) { Deny(channel, 4); throw new IOException(L.T("Máy này không hỗ trợ duyệt")); }
                if (result.Size < 0 || result.Kind > Pair || (result.Kind == Text && result.Size > MaxText))
                    throw new IOException(L.T("Dữ liệu không hợp lệ"));
                if (approve != null && result.Kind != Pair && !approve(result))
                {
                    Deny(channel, 3);
                    throw new IOException(L.T("Đã từ chối file từ ") + result.Sender);
                }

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

                job.Total = result.Size;
                if (result.Kind == Pair)
                {
                    WriteBE(reply, 0, 8);
                    channel.Send(reply.ToArray());
                    return result;
                }
                if (result.Kind == Text)
                {
                    WriteBE(reply, 0, 8);
                    channel.Send(reply.ToArray());
                    var text = new MemoryStream();
                    Pull(channel, text, result.Size, job);
                    result.Text = Encoding.UTF8.GetString(text.ToArray());
                }
                else result.Path = SaveFile(channel, reply, dir, result, Sha(senderId, transferKey), job);
                channel.Send(new byte[] { 0 });
                return result;
            }
        }
    }

    static void Deny(Channel channel, byte status)
    {
        channel.Send(new byte[] { status, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
    }

    static string SaveFile(Channel channel, MemoryStream reply, string dir, Received info, byte[] identity, Job job)
    {
        var relative = SafePath(info.Name);
        var folder = Path.Combine(dir, Path.GetDirectoryName(relative));
        Directory.CreateDirectory(folder);
        // Tên file dở dang cố định theo máy gửi và file, để lần sau gửi tiếp được
        var part = Path.Combine(folder, "~" + Peers.Hex(identity).Substring(0, 12) + ".part");
        bool done = false;
        try
        {
            using (var file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                long offset = file.Length <= info.Size ? file.Length : 0;
                file.SetLength(offset);
                file.Position = offset;
                WriteBE(reply, offset, 8);
                channel.Send(reply.ToArray());
                job.Skip(offset);
                Pull(channel, file, info.Size - offset, job);
            }
            lock (typeof(Proto))
            {
                var saved = FreePath(folder, Path.GetFileName(relative));
                System.IO.File.Move(part, saved);
                done = true;
                return saved;
            }
        }
        finally
        {
            // Đứt mạng thì giữ lại phần đã nhận; người dùng huỷ thì xoá
            if (!done && job.Cancelled && System.IO.File.Exists(part)) System.IO.File.Delete(part);
        }
    }

    static void Pull(Channel channel, Stream to, long size, Job job)
    {
        for (long left = size; left > 0; )
        {
            var data = channel.Receive();
            if (data.Length == 0 || data.Length > left) throw new IOException(L.T("Dữ liệu không hợp lệ"));
            to.Write(data, 0, data.Length);
            left -= data.Length;
            if (job != null) job.Add(data.Length);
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

    public static string FreePath(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        for (int i = 1; System.IO.File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + " (" + i + ")" + Path.GetExtension(name));
        return path;
    }

    // Khoá nhận diện file: cùng tên, kích thước, ngày sửa thì coi là cùng một file
    public static byte[] TransferKey(string name, long size, long modified)
    {
        return Sha(Encoding.UTF8.GetBytes(name + "|" + size + "|" + modified)).Take(16).ToArray();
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
            if (length < 32 || length > MaxText + 64) throw new IOException(L.T("Dữ liệu không hợp lệ"));
            var body = ReadFully(net, (int)length);
            var mac = ReadFully(net, 32);
            if (!Mac(receiveMac, got++, body).SequenceEqual(mac)) throw new IOException(L.T("Dữ liệu bị sửa trên đường truyền"));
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
            if (n <= 0) throw new IOException(L.T("Đứt kết nối"));
            done += n;
        }
        return data;
    }
}
