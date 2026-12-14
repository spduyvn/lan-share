using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Cửa sổ mã QR ghép đôi. Trong lúc cửa sổ mở có một trang web nhỏ để camera điện thoại mở app.
class PairBox : Form
{
    public const int WebPort = 45456;

    // PIN nằm sau dấu # nên không bao giờ được gửi qua mạng; trang chỉ chuyển nó cho app trên chính điện thoại
    static string Page { get { return "<!doctype html><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'>"
        + "<title>LanShare</title><body style='font-family:sans-serif;text-align:center;padding:48px 24px'>"
        + L.T("<h2>Ghép đôi LanShare</h2><p><a id=a style='display:inline-block;background:#0e8f3a;color:#fff;padding:16px 28px;")
        + L.T("border-radius:12px;text-decoration:none;font-size:20px'>Mở LanShare để ghép đôi</a></p>")
        + L.T("<p style=color:#777>Cần cài LanShare trên điện thoại trước.</p>")
        + "<script>var p=new URLSearchParams(location.hash.slice(1)).get('p');document.getElementById('a').href="
        + "'intent://pair?h='+location.hostname+'&p='+encodeURIComponent(p)+'#Intent;scheme=lanshare;package=vn.spduy.lanshare;end'</script>"; } }

    readonly PictureBox picture = new PictureBox();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
    TcpListener web;
    int shown;

    public PairBox(Icon icon, string address, Func<int> pin)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = L.T("Ghép đôi bằng mã QR");
        Tag = "card";
        Font = new Font("Segoe UI", 9.5f);
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(340, 420);
        picture.SetBounds(30, 16, 280, 280);
        picture.SizeMode = PictureBoxSizeMode.CenterImage;
        picture.BackColor = Color.White;
        var help = new Label
        {
            Text = L.T("Trên điện thoại: mở LanShare, bấm \"Quét QR\"\nrồi xác nhận ghép đôi.\n(Quét bằng camera thường cũng được.)"),
            TextAlign = ContentAlignment.MiddleCenter
        };
        help.SetBounds(16, 306, 308, 64);
        var note = new Label { Text = L.T("Chỉ cho người bạn tin cậy quét mã này."), Tag = "sub", TextAlign = ContentAlignment.MiddleCenter };
        note.SetBounds(16, 380, 308, 24);
        Controls.AddRange(new Control[] { picture, help, note });
        ResumeLayout(false);

        Action draw = () =>
        {
            shown = pin();
            picture.Image = Qr.Draw("http://" + address + ":" + WebPort + "/#p=" + shown, picture.Width);
        };
        Load += delegate
        {
            Theme.Apply(this);
            draw();
            try
            {
                web = new TcpListener(IPAddress.Any, WebPort);
                web.Start();
                var listener = web;
                new Thread(() => Serve(listener)) { IsBackground = true }.Start();
            }
            catch (SocketException e) { help.Text = L.T("Không mở được trang ghép đôi: ") + e.Message; }
            timer.Start();
        };
        timer.Tick += delegate { if (pin() != shown) draw(); }; // PIN đổi thì vẽ lại
        FormClosed += delegate
        {
            timer.Stop();
            if (web != null) web.Stop();
        };
    }

    static void Serve(TcpListener listener)
    {
        while (true)
        {
            try
            {
                using (var client = listener.AcceptTcpClient())
                {
                    client.ReceiveTimeout = client.SendTimeout = 3000;
                    var net = client.GetStream();
                    net.Read(new byte[4096], 0, 4096);
                    var body = Encoding.UTF8.GetBytes(Page);
                    var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: "
                        + body.Length + "\r\nConnection: close\r\n\r\n");
                    net.Write(head, 0, head.Length);
                    net.Write(body, 0, body.Length);
                }
            }
            catch (IOException) { }
            catch (SocketException) { return; } // cửa sổ đã đóng
            catch (InvalidOperationException) { return; }
        }
    }
}
