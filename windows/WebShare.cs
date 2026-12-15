using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// Trang web nhỏ cho máy không cài app (iPhone dùng Safari). HTTP thường, không mã hoá:
// chỉ chạy khi người dùng mở cửa sổ iPhone, và mọi đường dẫn phải có mã bí mật lấy từ mã QR.
class WebShare : IDisposable
{
    public const int DefaultPort = 45457;
    const int MaxConnections = 16;
    const int Chunk = 65536;

    volatile string token;
    public string Token { get { return token; } }
    public DateTime LastSeen;                    // lần cuối trang trên iPhone hỏi tin
    public volatile string LastAddress;          // và từ địa chỉ nào
    public Action<string> Connected = address => { }; // có máy mới mở trang
    public string Computer = Environment.MachineName;
    public string Version = "";
    public Func<string> Folder;                  // nơi lưu file iPhone gửi sang
    public Func<Received, bool> Approve;         // null = nhận luôn
    public Action<Received> Arrived;             // đã lưu xong một file hoặc nhận một đoạn chữ
    public Func<Job> Begin = () => new Job();    // để hiện tiến độ và cho huỷ
    public Action<Job> End = job => { };
    public Action<string> Failed = message => { };
    public volatile string Note = "";            // chữ laptop muốn đưa cho iPhone

    readonly Dictionary<int, string> shared = new Dictionary<int, string>(); // chỉ tải được các file này
    int nextId, connections;
    TcpListener listener;

    // saved: mã đã lưu để địa chỉ không đổi (khi "luôn bật"); null thì tạo mã mới
    public WebShare(string saved = null)
    {
        if (saved != null && saved.Length == 32) token = saved;
        else Renew();
    }

    // Đổi mã: địa chỉ cũ hết dùng được ngay
    public string Renew() { return token = Peers.Hex(Peers.Random(16)); }

    public void Start(int port)
    {
        listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        var current = listener;
        new Thread(() => Accept(current)) { IsBackground = true }.Start();
    }

    public void Dispose()
    {
        if (listener != null) listener.Stop();
        listener = null;
    }

    public int Share(string path)
    {
        lock (shared)
        {
            foreach (var item in shared) if (item.Value == path) return item.Key;
            shared[++nextId] = path;
            return nextId;
        }
    }

    public void Clear()
    {
        lock (shared) shared.Clear();
        Note = "";
    }

    void Accept(TcpListener server)
    {
        while (true)
        {
            TcpClient client;
            try { client = server.AcceptTcpClient(); }
            catch (SocketException) { return; }        // đã đóng
            catch (InvalidOperationException) { return; }
            if (Interlocked.Increment(ref connections) > MaxConnections)
            {
                Interlocked.Decrement(ref connections);
                client.Close();
                continue;
            }
            new Thread(() =>
            {
                try { using (client) Serve(client); }
                catch (IOException) { }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
                catch (Exception e) { Failed(e.Message); }
                finally { Interlocked.Decrement(ref connections); }
            }) { IsBackground = true }.Start();
        }
    }

    class Request
    {
        public string Method, Route, Type = "";
        public Dictionary<string, string> Query = new Dictionary<string, string>();
        public long Length;
        public string Get(string name) { string value; return Query.TryGetValue(name, out value) ? value : ""; }
    }

    // Đọc phần đầu HTTP; null nếu không hợp lệ hoặc sai mã bí mật
    Request Read(Stream net)
    {
        var head = new StringBuilder();
        while (head.Length < 4 || head.ToString(head.Length - 4, 4) != "\r\n\r\n")
        {
            int b = net.ReadByte();
            if (b < 0 || head.Length > 16384) return null;
            head.Append((char)b);
        }
        var lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
        var first = lines.Length > 0 ? lines[0].Split(' ') : new string[0];
        if (first.Length != 3) return null;
        var request = new Request { Method = first[0] };

        var target = first[1].Split(new[] { '?' }, 2);
        var prefix = "/" + Token + "/";
        if (!target[0].StartsWith(prefix, StringComparison.Ordinal)) return null;
        request.Route = target[0].Substring(prefix.Length);
        if (target.Length > 1)
            foreach (var pair in target[1].Split('&'))
            {
                var part = pair.Split(new[] { '=' }, 2);
                if (part.Length == 2) request.Query[part[0]] = Uri.UnescapeDataString(part[1]);
            }
        foreach (var line in lines)
            if (line.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase))
                request.Type = line.Substring(13).Split(';')[0].Trim().ToLowerInvariant();
            else if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                && !long.TryParse(line.Substring(15).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out request.Length))
                return null;
        return request;
    }

    void Serve(TcpClient client)
    {
        client.ReceiveTimeout = client.SendTimeout = 30000;
        var net = client.GetStream();
        var request = Read(net);
        if (request == null) { Reply(net, "404 Not Found", "text/plain", ""); return; }

        bool get = request.Method == "GET", post = request.Method == "POST";
        if (get && request.Route == "") Reply(net, "200 OK", "text/html; charset=utf-8", Page());
        else if (get && request.Route == "state")
        {
            LastSeen = DateTime.UtcNow;
            var from = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
            if (from != LastAddress) Connected(LastAddress = from);
            Reply(net, "200 OK", "application/json; charset=utf-8", State());
        }
        else if (get && request.Route == "note") Reply(net, "200 OK", "text/plain; charset=utf-8", Note);
        else if (get && request.Route.StartsWith("file/", StringComparison.Ordinal)) Download(net, request);
        else if (post && request.Route == "ask") Ask(net, request);
        else if (post && request.Route == "up") Upload(client, net, request);
        else if (post && request.Route == "text") TakeText(net, request);
        else Reply(net, "404 Not Found", "text/plain", "");
    }

    static void Head(Stream net, string status, string type, long length, string extra)
    {
        var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + length
            + "\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n"
            + extra + "\r\n");
        net.Write(head, 0, head.Length);
    }

    static void Reply(Stream net, string status, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        Head(net, status, type, bytes.Length, type.StartsWith("text/html")
            ? "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data: blob:; media-src blob:\r\n"
            : "");
        net.Write(bytes, 0, bytes.Length);
    }

    // Chỉ những kiểu ảnh này được mở thẳng trong trình duyệt; mọi thứ khác luôn tải về
    static string ImageType(string name)
    {
        switch (Path.GetExtension(name).ToLowerInvariant())
        {
            case ".jpg": case ".jpeg": return "image/jpeg";
            case ".png": return "image/png";
            case ".gif": return "image/gif";
            case ".webp": return "image/webp";
            case ".heic": return "image/heic";
            default: return null;
        }
    }

    void Download(Stream net, Request request)
    {
        int id;
        string path = null;
        var parts = request.Route.Split('/');
        if (parts.Length > 1 && int.TryParse(parts[1], out id)) lock (shared) shared.TryGetValue(id, out path);
        if (path == null || !File.Exists(path)) { Reply(net, "404 Not Found", "text/plain", ""); return; }
        var name = Path.GetFileName(path);
        var image = request.Get("view") == "1" ? ImageType(name) : null;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            long left = file.Length;
            Head(net, "200 OK", image ?? "application/octet-stream", left, "Content-Disposition: "
                + (image == null ? "attachment" : "inline") + "; filename*=UTF-8''" + Uri.EscapeDataString(name) + "\r\n");
            var buffer = new byte[Chunk];
            while (left > 0)
            {
                int n = file.Read(buffer, 0, (int)Math.Min(Chunk, left));
                if (n <= 0) break;
                net.Write(buffer, 0, n);
                left -= n;
            }
        }
    }

    static Received Describe(Request request, int kind, string name, long size)
    {
        int count;
        long total;
        var batch = request.Get("batch");
        // Không ghi đợt (gửi từ Phím tắt): mỗi lần một mã riêng, Count = 0 để máy tự gom thông báo
        bool loose = batch.Length == 0;
        if (loose) batch = Peers.Hex(Peers.Random(8));
        if (batch.Length > 40) batch = batch.Substring(0, 40);
        return new Received
        {
            Kind = kind,
            Sender = "Web",
            Name = name,
            Size = size,
            BatchId = "web-" + batch,
            Count = loose ? 0 : int.TryParse(request.Get("count"), out count) && count > 0 ? count : 1,
            Total = long.TryParse(request.Get("total"), out total) ? total : size
        };
    }

    // iPhone hỏi trước khi đẩy file lên, để khỏi gửi cả file rồi mới bị từ chối
    void Ask(Stream net, Request request)
    {
        long size;
        long.TryParse(request.Get("total"), out size);
        var info = Describe(request, Proto.File, Proto.SafeName(request.Get("name")), size);
        bool yes = Approve == null || Approve(info);
        Reply(net, yes ? "200 OK" : "403 Forbidden", "text/plain", "");
    }

    static void Skip(Stream net, long length)
    {
        var buffer = new byte[Chunk];
        while (length > 0)
        {
            int n = net.Read(buffer, 0, (int)Math.Min(Chunk, length));
            if (n <= 0) return;
            length -= n;
        }
    }

    // Phím tắt gửi tên không có đuôi (hoặc không gửi tên): đoán đuôi theo kiểu nội dung
    static string UploadName(Request request)
    {
        var name = request.Get("name");
        if (name.Length == 0) name = "iPhone-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        name = Proto.SafeName(name);
        if (Path.GetExtension(name).Length == 0)
            switch (request.Type)
            {
                case "image/jpeg": name += ".jpg"; break;
                case "image/png": name += ".png"; break;
                case "image/heic": name += ".heic"; break;
                case "video/quicktime": name += ".mov"; break;
                case "video/mp4": name += ".mp4"; break;
                case "application/pdf": name += ".pdf"; break;
                case "text/plain": name += ".txt"; break;
            }
        return name;
    }

    void Upload(TcpClient client, Stream net, Request request)
    {
        var info = Describe(request, Proto.File, UploadName(request), request.Length);
        if (Approve != null && !Approve(info))
        {
            Skip(net, request.Length);
            Reply(net, "403 Forbidden", "text/plain", "");
            return;
        }
        var folder = Folder();
        Directory.CreateDirectory(folder);
        var part = Path.Combine(folder, "~" + Peers.Hex(Peers.Random(6)) + ".part");
        var job = Begin();
        try
        {
            job.Total = request.Length;
            job.Attach(client);
            using (var file = File.Create(part))
            {
                var buffer = new byte[Chunk];
                for (long left = request.Length; left > 0; )
                {
                    int n = net.Read(buffer, 0, (int)Math.Min(Chunk, left));
                    if (n <= 0) throw new IOException(L.T("Đứt kết nối"));
                    file.Write(buffer, 0, n);
                    left -= n;
                    job.Add(n);
                }
            }
            lock (typeof(Proto))
            {
                info.Path = Proto.FreePath(folder, info.Name);
                File.Move(part, info.Path);
            }
            info.Name = Path.GetFileName(info.Path);
            Arrived(info);
            Reply(net, "200 OK", "text/plain", "");
        }
        finally
        {
            if (File.Exists(part)) File.Delete(part);
            End(job);
        }
    }

    void TakeText(Stream net, Request request)
    {
        if (request.Length > Proto.MaxText) { Reply(net, "413 Payload Too Large", "text/plain", ""); return; }
        var data = new MemoryStream();
        var buffer = new byte[Chunk];
        while (data.Length < request.Length)
        {
            int n = net.Read(buffer, 0, (int)Math.Min(Chunk, request.Length - data.Length));
            if (n <= 0) return;
            data.Write(buffer, 0, n);
        }
        var info = Describe(request, Proto.Text, "", data.Length);
        info.Count = 1;
        info.Text = Encoding.UTF8.GetString(data.ToArray());
        if (Approve != null && !Approve(info)) { Reply(net, "403 Forbidden", "text/plain", ""); return; }
        Arrived(info);
        Reply(net, "200 OK", "text/plain", "");
    }

    // Chuỗi JSON, an toàn cả khi nằm trong thẻ <script>
    static string Quote(string value)
    {
        var result = new StringBuilder("\"");
        foreach (var c in value)
            if (c == '"' || c == '\\') result.Append('\\').Append(c);
            else if (c < ' ' || c == '<' || c == '>' || c == '&' || c == (char)0x2028 || c == (char)0x2029)
                result.Append("\\u").Append(((int)c).ToString("x4"));
            else result.Append(c);
        return result.Append('"').ToString();
    }

    string State()
    {
        var files = new List<string>();
        lock (shared)
            foreach (var item in shared)
            {
                var file = new FileInfo(item.Value);
                if (file.Exists)
                    files.Add("{\"id\":" + item.Key + ",\"name\":" + Quote(file.Name) + ",\"size\":" + file.Length
                        + ",\"image\":" + (ImageType(file.Name) == null ? "false" : "true") + "}");
            }
        return "{\"note\":" + Quote(Note) + ",\"files\":[" + string.Join(",", files.ToArray()) + "]}";
    }

    string Page()
    {
        var words = new Dictionary<string, string>
        {
            { "to", L.T("GỬI ĐẾN") }, { "settings", L.T("Cài đặt") }, { "history", L.T("Lịch sử") }, { "all", L.T("Tất cả") },
            { "photos", L.T("Ảnh") }, { "videos", L.T("Video") }, { "selectAll", L.T("Chọn hết") }, { "clearSel", L.T("Bỏ chọn") },
            { "others", L.T("File khác") }, { "text", L.T("Văn bản") }, { "send", L.T("Gửi") }, { "sendN", L.T("Gửi ") },
            { "files", L.T(" file") }, { "pick", L.T("Chọn ảnh") }, { "cancel", L.T("Huỷ") }, { "close", L.T("Đóng") },
            { "nothing", L.T("Chưa có gì") }, { "sendText", L.T("Gửi văn bản") }, { "textHint", L.T("Nội dung sẽ vào clipboard máy nhận") },
            { "version", L.T("Phiên bản ") }, { "appearance", L.T("Giao diện") },
            { "themeFollow", L.T("Theo hệ thống") }, { "themeLight", L.T("Sáng") }, { "themeDark", L.T("Tối") },
            { "from", L.T("Từ laptop") }, { "copy", L.T("Chép") }, { "copied", L.T("Đã chép") }, { "openLink", L.T("Mở liên kết") },
            { "view", L.T("Xem") }, { "download", L.T("Tải về") }, { "hold", L.T("Nhấn giữ ảnh để lưu vào Ảnh") },
            { "declined", L.T("Laptop đã từ chối nhận") }, { "failed", L.T("Gửi không thành công") },
            { "lost", L.T("Mất kết nối với laptop. Mở lại cửa sổ Mã QR trên laptop rồi quét lại mã.") },
            { "sending", L.T("Đang gửi ") }, { "sent", L.T("Đã gửi ") }, { "textSent", L.T("Đã gửi chữ sang laptop") },
            { "left", L.T("/s · còn ") }, { "cancelled", L.T("Đã huỷ") }, { "fresh", L.T("Có nội dung mới từ laptop") },
            { "tip", L.T("Mẹo: giữ một ảnh rồi kéo để chọn nhiều") }, { "receiver", L.T("Máy nhận: ") },
            { "empty", L.T("Chọn ảnh hoặc video từ máy này.\nKhông có gì được gửi khi bạn chưa bấm Gửi.") },
            { "connected", L.T("Đã kết nối") }
        };
        var list = new List<string>();
        foreach (var word in words) list.Add(Quote(word.Key) + ":" + Quote(word.Value));
        return Html.Replace("LANG", L.English ? "en" : "vi")
            .Replace("WORDS", "{" + string.Join(",", list.ToArray()) + "}")
            .Replace("COMPUTER", Quote(Computer))
            .Replace("LOGO", WebLogo.Png)
            .Replace("VERSION", Quote(Version));
    }

    // Giao diện lấy theo app Android: cùng bố cục, màu sáng/tối, chip, thẻ và thanh dưới
    const string Html = @"<!doctype html><html lang=LANG><meta charset=utf-8>
<meta name=viewport content='width=device-width,initial-scale=1,viewport-fit=cover'>
<meta name=theme-color content='#F6F8F6' id=tc><title>LanShare</title>
<style>
:root{--bg:#F6F8F6;--card:#fff;--text:#16181D;--sub:#6B7280;--accent:#0E8F3A;--soft:#E8F6EB;--fill:#0E8F3A}
@media(prefers-color-scheme:dark){:root:not([data-theme=light]){--bg:#101412;--card:#1B211D;--text:#F1F5F2;--sub:#9AA6A0;--accent:#4CCB7A;--soft:#203527}}
:root[data-theme=dark]{--bg:#101412;--card:#1B211D;--text:#F1F5F2;--sub:#9AA6A0;--accent:#4CCB7A;--soft:#203527}
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
html{height:100%;background:var(--bg)}
body{height:100%;height:100dvh;margin:0 auto;max-width:720px;display:flex;flex-direction:column;background:var(--bg);color:var(--text);
font:16px -apple-system,system-ui,'Segoe UI',Roboto,sans-serif;padding-top:env(safe-area-inset-top)}
button{font:inherit;color:inherit;border:0;background:none}[hidden]{display:none!important}
.head{display:flex;align-items:center;padding:10px 8px 0 16px}.head img{width:32px;height:32px;border-radius:8px;margin-right:8px}
.head h1{flex:1;margin:0;font-size:24px}
.chip{font-size:13px;padding:7px 10px;border-radius:18px;white-space:nowrap}.chip.on{background:var(--soft)}.chip.acc{color:var(--accent)}
.card{background:var(--card);border-radius:16px;margin:8px 12px 0;padding:8px 10px 6px 14px}
.cap{font-size:12px;font-weight:700;color:var(--accent)}.row{display:flex;align-items:center}.row .grow{flex:1}
.strip{display:flex;gap:6px;padding:6px 0 4px}.peer{display:flex;align-items:center;gap:6px;background:var(--soft)}
.dot{width:8px;height:8px;border-radius:50%;background:var(--accent)}.dot.off{background:#d64541}
.sub{color:var(--sub);font-size:13px}#from{width:calc(100% - 24px);text-align:left;display:block;margin:8px 12px 0}
#from.new{outline:2px solid var(--accent)}
.filters{display:flex;align-items:center;padding:8px 12px}.filters .gap{flex:1}
#wrap{flex:1;min-height:0;position:relative;overflow:auto;-webkit-overflow-scrolling:touch}
#grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(108px,1fr));gap:2px;align-content:start;-webkit-touch-callout:none;user-select:none;-webkit-user-select:none}
.cell{position:relative;aspect-ratio:1;background:var(--soft);overflow:hidden}
.cell img,.cell video,.doc{position:absolute;inset:0;width:100%;height:100%;object-fit:cover;transition:transform .12s,border-radius .12s;pointer-events:none}
.cell.sel img,.cell.sel video,.cell.sel .doc{transform:scale(.84);border-radius:12px}
.doc{display:flex;flex-direction:column;align-items:center;justify-content:center;gap:4px;padding:8px;color:var(--accent);overflow:hidden}
.doc b{font-size:20px}.doc span{font-size:11px;color:var(--sub);max-width:100%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.check{position:absolute;top:6px;right:6px;width:24px;height:24px;border-radius:50%;background:var(--fill);color:#fff;display:none;
align-items:center;justify-content:center;font-size:14px;font-weight:700;box-shadow:0 0 0 2px var(--bg)}.sel .check{display:flex}
.play{position:absolute;left:6px;bottom:4px;color:#fff;font-size:14px;text-shadow:0 0 4px #000}
#empty{position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;padding:0 32px;text-align:center;color:var(--sub);gap:12px;white-space:pre-line}
.btn{height:48px;border-radius:12px;padding:0 14px;background:var(--soft);color:var(--accent);font-size:15px}
.btn.fill{background:var(--fill);color:#fff;flex:1;margin-left:8px}.btn.small{height:44px}.btn+.btn{margin-left:8px}
.bottom{background:var(--card);padding:6px 12px calc(10px + env(safe-area-inset-bottom))}
#status{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;text-align:left;padding:4px 0}
#bar{height:4px;border-radius:2px;background:var(--soft);overflow:hidden;margin:2px 0 6px}#bar i{display:block;height:100%;width:0;background:var(--accent)}
.actions{display:flex}
.back{position:fixed;inset:0;background:rgba(0,0,0,.45);display:flex;align-items:center;justify-content:center;padding:24px;z-index:9}
.dlg{background:var(--card);border-radius:16px;padding:20px 20px 8px;width:100%;max-width:420px;max-height:80vh;display:flex;flex-direction:column}
.dlg h2{margin:0 0 12px;font-size:20px}.msg{overflow:auto;white-space:pre-wrap;overflow-wrap:anywhere;margin-bottom:8px;line-height:1.4}
.dbtn{display:flex;justify-content:flex-end;gap:4px}.tbtn{padding:12px;color:var(--accent);font-weight:600}
.dlg textarea{width:100%;min-height:96px;border:1px solid var(--soft);border-radius:12px;padding:10px;background:var(--bg);color:var(--text);font:inherit;margin-bottom:8px}
.item{display:flex;align-items:center;gap:10px;padding:10px 0;border-top:1px solid var(--soft)}.item .name{flex:1;min-width:0;overflow-wrap:anywhere}
.item img{width:44px;height:44px;border-radius:8px;object-fit:cover}.item a{color:var(--accent);font-weight:600;text-decoration:none;padding:6px}
.choice{display:block;width:100%;text-align:left;padding:14px 4px}.choice.on{color:var(--accent);font-weight:600}
</style>
<div class=head><img src='LOGO' alt=''><h1>LanShare</h1><button class=chip id=settings></button><button class=chip id=history></button></div>
<div class=card><div class=cap id=toCap></div><div class=strip><span class='chip peer'><i class=dot id=dot></i><span id=computer></span></span></div></div>
<button class='card' id=from hidden><div class=row><div class=grow><div class=cap id=fromCap></div><div class=sub id=fromSub></div></div><span class='chip acc' id=fromGo>&rsaquo;</span></div></button>
<div class=filters><button class='chip' id=f0></button><button class=chip id=f1></button><button class=chip id=f2></button><span class=gap></span>
<button class='chip acc' id=all></button></div>
<div id=wrap><div id=grid></div><div id=empty><div id=emptyText></div><button class='btn fill' id=emptyBtn style='flex:none;margin:0;padding:0 24px'></button></div></div>
<div class=bottom><div class=row><button class=sub id=status></button><button class='chip acc' id=stop hidden></button></div><div id=bar hidden><i></i></div>
<div class=actions><button class=btn id=others></button><button class=btn id=textBtn></button><button class='btn fill' id=send></button></div></div>
<input type=file id=media accept='image/*,video/*' multiple hidden><input type=file id=other multiple hidden>
<script>
var S=WORDS,$=function(i){return document.getElementById(i)},items=[],filter=0,busy=false,current=null,stopped=false,uid=0,
known=null,lastNote='',lastState='',state={note:'',files:[]},theme='0',press=null,hist=[];
try{theme=localStorage.theme||'0';hist=JSON.parse(localStorage.h||'[]')}catch(e){}
function keep(k,v){try{localStorage[k]=v}catch(e){}}
function el(tag,cls,text){var e=document.createElement(tag);if(cls)e.className=cls;if(text!=null)e.textContent=text;return e}
function size(n){return n<1048576?Math.ceil(n/1024)+' KB':(n/1048576).toFixed(1)+' MB'}
function applyTheme(){var r=document.documentElement;if(theme=='1')r.dataset.theme='light';else if(theme=='2')r.dataset.theme='dark';else delete r.dataset.theme;
var dark=theme=='2'||(theme!='1'&&matchMedia('(prefers-color-scheme:dark)').matches);$('tc').content=dark?'#101412':'#F6F8F6'}
function dialog(title,body,buttons){var back=el('div','back'),box=el('div','dlg');if(title)box.appendChild(el('h2','',title));
if(typeof body=='string')box.appendChild(el('div','msg',body));else if(body)box.appendChild(body);
var row=el('div','dbtn');buttons.forEach(function(b){var x=el('button','tbtn',b[0]);x.onclick=function(){back.remove();if(b[1])b[1]()};row.appendChild(x)});
box.appendChild(row);back.appendChild(box);back.onclick=function(e){if(e.target==back)back.remove()};document.body.appendChild(back);return back}
function say(t){$('status').textContent=t}
function log(t){if(t){hist.unshift(new Date().toTimeString().slice(0,5)+'  '+t);hist=hist.slice(0,40);keep('h',JSON.stringify(hist))}}
$('settings').textContent=S.settings;$('history').textContent=S.history;$('toCap').textContent=S.to;$('computer').textContent=COMPUTER;
$('f0').textContent=S.all;$('f1').textContent=S.photos;$('f2').textContent=S.videos;$('others').textContent=S.others;$('textBtn').textContent=S.text;
$('stop').textContent=S.cancel;$('fromCap').textContent=S.from.toUpperCase();$('emptyText').textContent=S.empty;$('emptyBtn').textContent=S.pick;
say(S.tip);applyTheme();
$('history').onclick=function(){dialog(S.history,hist.length?hist.join('\n\n'):S.nothing,[[S.close]])};
$('status').onclick=$('history').onclick;
$('settings').onclick=function(){var names=[S.themeFollow,S.themeLight,S.themeDark],body=el('div');
names.forEach(function(n,i){var b=el('button','choice'+(theme==i?' on':''),n);b.onclick=function(){theme=String(i);keep('theme',theme);applyTheme();d.remove()};body.appendChild(b)});
body.appendChild(el('div','sub',S.version+VERSION));var d=dialog(S.appearance,body,[[S.close]])};
function find(id){for(var i=0;i<items.length;i++)if(items[i].id==id)return items[i]}
function shown(it){return filter==0||(filter==1&&it.kind=='image')||(filter==2&&it.kind=='video')}
function paint(it){if(it.cell)it.cell.classList.toggle('sel',it.sel)}
function set(id,v){var it=find(id);if(it&&it.sel!=v){it.sel=v;paint(it);update()}}
function render(){var g=$('grid');g.textContent='';items.forEach(function(it){if(!shown(it))return;if(!it.cell){var c=el('div','cell'+(it.sel?' sel':''));c.dataset.id=it.id;
if(it.kind=='image'){var im=new Image();im.src=it.url;im.decoding='async';im.alt='';c.appendChild(im)}
else if(it.kind=='video'){var v=document.createElement('video');v.src=it.url+'#t=0.1';v.preload='metadata';v.muted=true;v.playsInline=true;c.appendChild(v);c.appendChild(el('div','play','▶'))}
else{var d=el('div','doc'),x=(it.file.name.split('.').pop()||'').slice(0,5).toUpperCase();d.appendChild(el('b','',x));d.appendChild(el('span','',it.file.name));c.appendChild(d)}
c.appendChild(el('div','check','✓'));it.cell=c}g.appendChild(it.cell)});
['f0','f1','f2'].forEach(function(k,i){$(k).classList.toggle('on',filter==i)});update()}
function update(){var sel=items.filter(function(i){return i.sel}),vis=items.filter(shown);
$('send').textContent=sel.length?S.sendN+sel.length+S.files:S.pick;
$('all').textContent=vis.length&&vis.every(function(i){return i.sel})?S.clearSel:S.selectAll;$('all').hidden=!vis.length;
$('empty').hidden=items.length>0;$('grid').hidden=!items.length;if(!busy)$('send').disabled=false}
function add(files){Array.from(files).forEach(function(f){var kind=/^image\//.test(f.type)||/\.(jpe?g|png|gif|webp|heic|heif)$/i.test(f.name)?'image':/^video\//.test(f.type)||/\.(mp4|mov|m4v|webm)$/i.test(f.name)?'video':'file';
items.push({id:++uid,file:f,kind:kind,url:kind=='file'?'':URL.createObjectURL(f),sel:true})});render()}
function drop(ids){items=items.filter(function(it){if(ids.indexOf(it.id)<0)return true;if(it.url)URL.revokeObjectURL(it.url);return false});render()}
$('media').onchange=function(){add(this.files);this.value=''};$('other').onchange=function(){add(this.files);this.value=''};
$('others').onclick=function(){$('other').click()};$('emptyBtn').onclick=function(){$('media').click()};
['f0','f1','f2'].forEach(function(k,i){$(k).onclick=function(){filter=i;render()}});
$('all').onclick=function(){var vis=items.filter(shown),v=!vis.every(function(i){return i.sel});vis.forEach(function(i){i.sel=v;paint(i)});update()};
var g=$('grid');
g.onclick=function(e){var c=e.target.closest('.cell');if(c){var it=find(c.dataset.id);set(it.id,!it.sel)}};
// Giữ rồi kéo để chọn nhiều, như trong app
g.addEventListener('touchstart',function(e){var c=e.target.closest('.cell');if(!c||e.touches.length!=1)return;var t=e.touches[0],p=press={x:t.clientX,y:t.clientY,drag:false};
p.timer=setTimeout(function(){p.drag=true;p.value=!find(c.dataset.id).sel;set(c.dataset.id,p.value);if(navigator.vibrate)navigator.vibrate(10)},350)},{passive:true});
g.addEventListener('touchmove',function(e){var p=press;if(!p)return;var t=e.touches[0];
if(!p.drag){if(Math.abs(t.clientX-p.x)+Math.abs(t.clientY-p.y)>10){clearTimeout(p.timer);press=null}return}
e.preventDefault();var u=document.elementFromPoint(t.clientX,t.clientY),c=u&&u.closest&&u.closest('.cell');if(c)set(c.dataset.id,p.value)},{passive:false});
function endPress(e){var p=press;press=null;if(!p)return;clearTimeout(p.timer);if(p.drag&&e.cancelable)e.preventDefault()}
g.addEventListener('touchend',endPress,{passive:false});g.addEventListener('touchcancel',endPress,{passive:true});
function send(url,body,progress){return new Promise(function(done,fail){var x=new XMLHttpRequest();current=x;x.open('POST',url);x.onabort=function(){fail(S.cancelled)};
if(progress)x.upload.onprogress=progress;x.onload=function(){x.status==200?done():fail(x.status==403?S.declined:S.failed)};x.onerror=function(){fail(S.failed)};x.send(body)})}
function busyUi(on){busy=on;$('stop').hidden=!on;$('bar').hidden=!on;$('bar').firstChild.style.width='0';$('send').style.opacity=on?.5:1}
async function upload(list){var total=list.reduce(function(a,i){return a+i.file.size},0),done=0,sentIds=[],started=Date.now(),
batch=Date.now().toString(36)+Math.random().toString(36).slice(2,8),q='batch='+batch+'&count='+list.length+'&total='+total;stopped=false;busyUi(true);
try{say(S.sending+'0/'+list.length);await send('ask?'+q+'&name='+encodeURIComponent(list[0].file.name),null);
for(var i=0;i<list.length;i++){var f=list[i].file,head=S.sending+(i+1)+'/'+list.length;if(stopped)throw S.cancelled;say(head);
await send('up?'+q+'&name='+encodeURIComponent(f.name),f,function(e){var moved=done+e.loaded,speed=moved/Math.max((Date.now()-started)/1000,.1),
left=Math.ceil(Math.max(total-moved,0)/Math.max(speed,1));$('bar').firstChild.style.width=Math.min(100,total?moved*100/total:0)+'%';
say(head+' · '+Math.min(100,Math.floor(total?moved*100/total:0))+'% · '+size(speed)+S.left+Math.floor(left/60)+':'+('0'+left%60).slice(-2))});
done+=f.size;sentIds.push(list[i].id);log(S.sent+f.name)}
say(S.sent+list.length+S.files)}catch(e){say(e);log(e+' ('+sentIds.length+'/'+list.length+')')}
current=null;busyUi(false);drop(sentIds)}
$('stop').onclick=function(){stopped=true;if(current)current.abort()};
$('send').onclick=function(){if(busy)return;var list=items.filter(function(i){return i.sel});if(!list.length){$('media').click();return}
var total=list.reduce(function(a,i){return a+i.file.size},0);
dialog(S.sendN+list.length+S.files+' ('+size(total)+')?',S.receiver+COMPUTER,[[S.cancel],[S.send,function(){upload(list)}]])};
$('textBtn').onclick=function(){var t=el('textarea');t.placeholder=S.textHint;
dialog(S.sendText,t,[[S.cancel],[S.send,async function(){var v=t.value;if(!v)return;try{await send('text',v);say(S.textSent);log(S.textSent)}catch(e){say(e)}}]]);t.focus()};
function link(text,href){var a=el('a','',text);a.href=href;return a}
function laptop(){var body=el('div'),found=(state.note||'').match(/https?:\/\/[^\s]+/i);
if(state.note){var n=el('textarea');n.readOnly=true;n.value=state.note;body.appendChild(n);var row=el('div','dbtn'),c=el('button','tbtn',S.copy);
c.onclick=function(){n.focus();n.setSelectionRange(0,n.value.length);document.execCommand('copy');say(S.copied)};row.appendChild(c);
if(found){var o=link(S.openLink,found[0]);o.className='tbtn';o.target='_blank';o.rel='noreferrer';o.style.textDecoration='none';row.appendChild(o)}body.appendChild(row)}
var images=false;state.files.slice().reverse().forEach(function(f){var row=el('div','item'),url='file/'+f.id+'/'+encodeURIComponent(f.name);
if(f.image){images=true;var im=new Image();im.src=url+'?view=1';im.alt='';row.appendChild(im)}
var name=el('div','name',f.name);name.appendChild(el('div','sub',size(f.size)));row.appendChild(name);
if(f.image)row.appendChild(link(S.view,url+'?view=1'));row.appendChild(link(S.download,url));body.appendChild(row)});
if(images)body.appendChild(el('div','sub',S.hold));return body}
$('from').onclick=function(){$('from').classList.remove('new');dialog(S.from,laptop(),[[S.close]])};
function show(next){var news=known!==null&&((next.note!==lastNote&&!!next.note)||next.files.some(function(f){return !known[f.id]}));
state=next;known={};next.files.forEach(function(f){known[f.id]=1});lastNote=next.note;
$('from').hidden=!(next.note||next.files.length);$('fromSub').textContent=(next.files.length?next.files.length+S.files:'')+(next.files.length&&next.note?' · ':'')+(next.note?S.text:'');
if(news){$('from').classList.add('new');say(S.fresh);log(S.fresh);if(document.hidden)document.title='● LanShare'}}
async function poll(){try{var r=await fetch('state');if(!r.ok)throw 0;var t=await r.text();$('dot').classList.remove('off');if(t!==lastState){lastState=t;show(JSON.parse(t))}}
catch(e){$('dot').classList.add('off');if(!busy)say(S.lost)}setTimeout(poll,3000)}
document.onvisibilitychange=function(){if(!document.hidden)document.title='LanShare'};
render();poll();
</script></html>";
}
