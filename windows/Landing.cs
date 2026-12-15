using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// Trang mở ra khi quét mã QR bằng camera: iPhone vào thẳng bản web, Android chọn mở app, tải app hoặc dùng web.
// PIN và mã web nằm sau dấu # nên trình duyệt không gửi chúng khi tải trang này.
class Landing : IDisposable
{
    public const int DefaultPort = 45456;

    public Func<byte[]> Apk = () => null; // null = không có APK để tải
    TcpListener listener;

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

    void Accept(TcpListener server)
    {
        while (true)
        {
            TcpClient client;
            try { client = server.AcceptTcpClient(); }
            catch (SocketException) { return; } // cửa sổ đã đóng
            catch (InvalidOperationException) { return; }
            new Thread(() =>
            {
                try { using (client) Serve(client); }
                catch (IOException) { }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
            }) { IsBackground = true }.Start();
        }
    }

    void Serve(TcpClient client)
    {
        client.ReceiveTimeout = client.SendTimeout = 10000;
        var net = client.GetStream();
        var head = new StringBuilder();
        while (head.Length < 4 || head.ToString(head.Length - 4, 4) != "\r\n\r\n")
        {
            int b = net.ReadByte();
            if (b < 0 || head.Length > 16384) return;
            head.Append((char)b);
        }
        var first = head.ToString().Split('\r')[0].Split(' ');
        var path = first.Length == 3 && first[0] == "GET" ? first[1].Split('?')[0] : "";
        var apk = path == "/" || path == "/app.apk" ? Apk() : null;
        if (path == "/") Reply(net, "200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(Page(apk != null)), "");
        else if (path == "/app.apk" && apk != null)
            Reply(net, "200 OK", "application/vnd.android.package-archive", apk, "Content-Disposition: attachment; filename=LanShare.apk\r\n");
        else Reply(net, "404 Not Found", "text/plain", new byte[0], "");
    }

    static void Reply(Stream net, string status, string type, byte[] body, string extra)
    {
        var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length
            + "\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n"
            + extra + "\r\n");
        net.Write(head, 0, head.Length);
        net.Write(body, 0, body.Length);
    }

    static string Page(bool hasApk)
    {
        return Html.Replace("LANG", L.English ? "en" : "vi")
            .Replace("HASAPK", hasApk ? "true" : "false")
            .Replace("T_OPEN", L.T("Mở app LanShare"))
            .Replace("T_GET", L.T("Tải app (APK)"))
            .Replace("T_WEB", L.T("Dùng bản web"))
            .Replace("T_MISSING", L.T("Máy này chưa cài app. Tải app bên dưới, hoặc dùng bản web."))
            .Replace("T_NOTE", L.T("Cài xong thì quét lại mã để ghép đôi. Android sẽ hỏi quyền cài từ trình duyệt."))
            .Replace("T_AGAIN", L.T("Hãy quét lại mã QR trên laptop."));
    }

    const string Html = @"<!doctype html><html lang=LANG><meta charset=utf-8>
<meta name=viewport content='width=device-width,initial-scale=1'><title>LanShare</title>
<style>
body{margin:0;padding:40px 24px;font:17px system-ui,sans-serif;text-align:center;background:#f3f7f4;color:#161e19}
@media (prefers-color-scheme:dark){body{background:#101412;color:#f1f5f2}}
h1{color:#0e8f3a;margin:0 0 24px}a{display:block;margin:12px auto;max-width:340px;padding:16px;border-radius:12px;
background:#0e8f3a;color:#fff;font-weight:600;text-decoration:none}a.soft{background:none;border:2px solid #0e8f3a;color:#0e8f3a}
p{opacity:.7;font-size:14px}[hidden]{display:none!important}
</style>
<h1>LanShare</h1><p id=missing hidden>T_MISSING</p><p id=again hidden>T_AGAIN</p>
<a id=open hidden>T_OPEN</a><a id=get class=soft href=app.apk hidden>T_GET</a><a id=web class=soft hidden>T_WEB</a>
<p id=note hidden>T_NOTE</p>
<script>
var q=new URLSearchParams(location.hash.slice(1)),pin=q.get('p')||'',token=q.get('w')||'',noapp=q.get('noapp'),$=function(i){return document.getElementById(i)};
var web=/^[0-9a-f]{32}$/.test(token)?'http://'+location.hostname+':45457/'+token+'/':'';
var ua=navigator.userAgent,apple=/iPhone|iPad|iPod/.test(ua)||(/Macintosh/.test(ua)&&navigator.maxTouchPoints>1),android=/Android/.test(ua);
if(apple&&web)location.replace(web);
else{if(web){$('web').href=web;$('web').hidden=false}
if(android){if(/^\d{6}$/.test(pin)){var back=location.href.split('#')[0]+'#p='+pin+'&w='+token+'&noapp=1';
$('open').href='intent://pair?h='+location.hostname+'&p='+pin+'#Intent;scheme=lanshare;package=vn.spduy.lanshare;S.browser_fallback_url='+encodeURIComponent(back)+';end';
$('open').hidden=!!noapp}
$('missing').hidden=!noapp;$('get').hidden=$('note').hidden=!HASAPK}
if(!web&&!android)$('again').hidden=false}
</script></html>";
}
