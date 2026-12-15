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

    public List<KeyValuePair<int, string>> Shared()
    {
        lock (shared) return new List<KeyValuePair<int, string>>(shared);
    }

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

    public void Unshare(int id) { lock (shared) shared.Remove(id); }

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
            ? "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'\r\n"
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
            Sender = "iPhone",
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
            { "send", L.T("Gửi sang laptop") }, { "pick", L.T("Chọn ảnh hoặc file") }, { "sendText", L.T("Gửi chữ") },
            { "hint", L.T("Dán hoặc gõ chữ, đường link") }, { "textSent", L.T("Đã gửi chữ sang laptop") },
            { "sending", L.T("Đang gửi ") }, { "sent", L.T("Đã gửi ") }, { "from", L.T("Từ laptop") },
            { "empty", L.T("Chưa có gì từ laptop") }, { "copy", L.T("Chép") }, { "copied", L.T("Đã chép") },
            { "view", L.T("Xem") }, { "download", L.T("Tải về") }, { "hold", L.T("Nhấn giữ ảnh để lưu vào Ảnh") },
            { "declined", L.T("Laptop đã từ chối nhận") }, { "failed", L.T("Gửi không thành công") },
            { "lost", L.T("Mất kết nối với laptop. Mở lại cửa sổ iPhone trên laptop rồi quét lại mã.") },
            { "left", L.T("/s · còn ") }, { "cancel", L.T("Huỷ") }, { "cancelled", L.T("Đã huỷ") },
            { "history", L.T("Lịch sử") }, { "clear", L.T("Xoá hết") }, { "open", L.T("Mở liên kết") },
            { "fresh", L.T("Có nội dung mới từ laptop") }
        };
        var list = new List<string>();
        foreach (var word in words) list.Add(Quote(word.Key) + ":" + Quote(word.Value));
        return Html.Replace("LANG", L.English ? "en" : "vi")
            .Replace("WORDS", "{" + string.Join(",", list.ToArray()) + "}")
            .Replace("COMPUTER", Quote(Computer));
    }

    const string Html = @"<!doctype html><html lang=LANG><meta charset=utf-8>
<meta name=viewport content='width=device-width,initial-scale=1'><title>LanShare</title>
<style>
:root{--bg:#f3f7f4;--card:#fff;--ink:#161e19;--sub:#69766e;--line:#dbe3dd}
@media (prefers-color-scheme:dark){:root{--bg:#101412;--card:#1b211d;--ink:#f1f5f2;--sub:#9aa6a0;--line:#2c3530}}
*{box-sizing:border-box}body{margin:0;padding:16px;font:17px -apple-system,system-ui,sans-serif;background:var(--bg);color:var(--ink)}
h1{margin:4px 0 0;font-size:28px;color:#0e8f3a}h2{margin:0 0 10px;font-size:18px}
.sub{color:var(--sub);font-size:14px}.card{background:var(--card);border-radius:16px;padding:16px;margin-top:14px}
button,.button{display:block;width:100%;border:0;border-radius:12px;padding:14px;background:#0e8f3a;color:#fff;font:600 17px inherit;text-align:center}
textarea{width:100%;min-height:80px;border:1px solid var(--line);border-radius:12px;padding:10px;background:var(--bg);color:var(--ink);font:inherit;margin-bottom:10px}
progress{width:100%;margin-top:10px;accent-color:#0e8f3a}.row{display:flex;gap:10px;align-items:center;padding:10px 0;border-top:1px solid var(--line)}
.name{flex:1;min-width:0;overflow-wrap:anywhere}.row a{color:#0e8f3a;font-weight:600;text-decoration:none;padding:6px}
.fresh{background:rgba(14,143,58,.12)}.plain{background:none;color:#0e8f3a;padding:8px}#open{margin-top:10px;text-decoration:none}
[hidden]{display:none!important}
#status{position:sticky;bottom:8px;text-align:center;margin-top:14px;font-weight:600}
</style>
<h1>LanShare</h1><div class=sub id=computer></div>
<div class=card><h2 data-t=send></h2><label class=button><span data-t=pick></span><input type=file id=files multiple hidden></label>
<progress id=bar max=1 value=0 hidden></progress><button id=stop class=plain data-t=cancel hidden></button></div>
<div class=card><textarea id=text></textarea><button id=sendText data-t=sendText></button></div>
<div class=card><h2 data-t=from></h2><div id=noteBox hidden><textarea id=note readonly></textarea><button id=copy data-t=copy></button><a id=open class=button data-t=open target=_blank rel=noreferrer hidden></a></div>
<div id=list></div><div class=sub id=empty data-t=empty></div><div class=sub id=hold data-t=hold hidden></div></div>
<div class=card id=historyBox hidden><h2 data-t=history></h2><div id=history class=sub></div><button id=clear class=plain data-t=clear></button></div>
<div id=status></div>
<script>
var S=WORDS,$=function(id){return document.getElementById(id)},last='',busy=false,current=null,stopped=false,known=null,lastNote='';
document.querySelectorAll('[data-t]').forEach(function(e){e.textContent=S[e.dataset.t]});
$('computer').textContent=COMPUTER;$('text').placeholder=S.hint;
function say(t){$('status').textContent=t}
function log(t){var h=[];try{h=JSON.parse(localStorage.h||'[]')}catch(e){}
if(t){h.unshift(new Date().toTimeString().slice(0,5)+'  '+t);h=h.slice(0,30);try{localStorage.h=JSON.stringify(h)}catch(e){}}
$('historyBox').hidden=!h.length;$('history').textContent='';h.forEach(function(x){var d=document.createElement('div');d.textContent=x;$('history').appendChild(d)})}
$('clear').onclick=function(){try{localStorage.removeItem('h')}catch(e){}log()};log();
$('stop').onclick=function(){stopped=true;if(current)current.abort()};
function size(n){return n<1048576?Math.ceil(n/1024)+' KB':(n/1048576).toFixed(1)+' MB'}
function send(url,body,progress){return new Promise(function(done,fail){var x=new XMLHttpRequest();current=x;x.open('POST',url);
x.onabort=function(){fail(S.cancelled)};
if(progress)x.upload.onprogress=progress;x.onload=function(){x.status==200?done():fail(x.status==403?S.declined:S.failed)};
x.onerror=function(){fail(S.failed)};x.send(body)})}
$('files').onchange=async function(){var list=Array.from(this.files);this.value='';if(!list.length||busy)return;busy=true;
var total=list.reduce(function(a,f){return a+f.size},0),done=0,batch=Date.now().toString(36)+Math.random().toString(36).slice(2,8);
var q='batch='+batch+'&count='+list.length+'&total='+total,started=Date.now(),sentFiles=0;stopped=false;$('bar').hidden=false;$('stop').hidden=false;
try{say(S.sending+'0/'+list.length);await send('ask?'+q+'&name='+encodeURIComponent(list[0].name),null);
for(var i=0;i<list.length;i++){var f=list[i],head=S.sending+(i+1)+'/'+list.length;if(stopped)throw S.cancelled;say(head);
await send('up?'+q+'&name='+encodeURIComponent(f.name),f,function(e){var moved=done+e.loaded,speed=moved/Math.max((Date.now()-started)/1000,.1),
left=Math.ceil(Math.max(total-moved,0)/Math.max(speed,1));$('bar').value=total?moved/total:0;
say(head+' · '+Math.min(100,Math.floor(total?moved*100/total:0))+'% · '+size(speed)+S.left+Math.floor(left/60)+':'+('0'+left%60).slice(-2))});
done+=f.size;sentFiles++;log(S.sent+f.name)}
say(S.sent+list.length+' file')}catch(e){say(e);log(e+' ('+sentFiles+'/'+list.length+')')}
current=null;$('bar').hidden=true;$('stop').hidden=true;$('bar').value=0;busy=false};
$('sendText').onclick=async function(){var t=$('text').value;if(!t)return;
try{await send('text',t);$('text').value='';say(S.textSent);log(S.textSent)}catch(e){say(e)}};
$('copy').onclick=function(){var n=$('note');n.focus();n.setSelectionRange(0,n.value.length);document.execCommand('copy');say(S.copied)};
function link(text,href){var a=document.createElement('a');a.textContent=text;a.href=href;return a}
function show(state){$('noteBox').hidden=!state.note;$('note').value=state.note;var list=$('list');list.textContent='';var images=false;
var found=(state.note||'').match(/https?:\/\/[^\s]+/i);$('open').hidden=!found;if(found)$('open').href=found[0];
var news=known!==null&&(state.note!==lastNote&&!!state.note||state.files.some(function(f){return !known[f.id]}));
var before=known;known={};state.files.forEach(function(f){known[f.id]=1});lastNote=state.note;
if(news){say(S.fresh);log(S.fresh);if(document.hidden)document.title='● LanShare'}
state.files.slice().reverse().forEach(function(f){var row=document.createElement('div');row.className='row'+(before&&!before[f.id]?' fresh':'');var name=document.createElement('div');name.className='name';
name.textContent=f.name;var info=document.createElement('div');info.className='sub';
info.textContent=size(f.size);name.appendChild(info);row.appendChild(name);
var url='file/'+f.id+'/'+encodeURIComponent(f.name);if(f.image){images=true;row.appendChild(link(S.view,url+'?view=1'))}
row.appendChild(link(S.download,url));list.appendChild(row)});$('hold').hidden=!images;$('empty').hidden=!!(state.note||state.files.length)}
async function poll(){try{var r=await fetch('state');if(!r.ok)throw 0;var t=await r.text();if(t!==last){last=t;show(JSON.parse(t))}
if($('status').textContent===S.lost)say('')}catch(e){if(!busy)say(S.lost)}setTimeout(poll,3000)}
document.onvisibilitychange=function(){if(!document.hidden)document.title='LanShare'};
poll();
</script></html>";
}
