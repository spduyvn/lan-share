using System;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Windows.Forms;

// Cửa sổ mã QR duy nhất: quét để ghép đôi app Android, tải app, hoặc dùng bản web (iPhone, Android chưa cài app).
class PairBox : Form
{
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
    readonly Landing landing = new Landing { Apk = ReadApk };
    string shown = "";

    static byte[] ReadApk()
    {
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("LanShare.apk"))
        {
            if (resource == null) return null;
            var copy = new MemoryStream();
            resource.CopyTo(copy);
            return copy.ToArray();
        }
    }

    // web = null nếu không mở được cổng web; keep: đang "luôn bật"; save: lưu mã (null = bỏ luôn bật)
    public PairBox(Icon icon, string address, Func<int> pin, WebShare web, bool keep, Action<string> save)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = L.T("Mã QR");
        Tag = "card";
        Font = new Font("Segoe UI", 9.5f);
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(380, 560);

        var picture = new PictureBox { SizeMode = PictureBoxSizeMode.CenterImage, BackColor = Color.White };
        picture.SetBounds(50, 14, 280, 280);
        var scan = L.T("Quét bằng camera điện thoại, cùng mạng với laptop.\nAndroid đã cài app: dùng nút \"Quét QR\" trong app.");
        var help = new Label { Text = scan, TextAlign = ContentAlignment.MiddleCenter };
        help.SetBounds(12, 302, 356, 56);
        var always = new CheckBox { Text = L.T("Giữ web luôn bật"), Checked = keep, Enabled = web != null };
        always.SetBounds(16, 366, 348, 24);
        var renew = new Button { Text = L.T("Đổi mã"), FlatStyle = FlatStyle.Flat, Enabled = web != null };
        renew.SetBounds(16, 396, 170, 30);
        var copy = new Button { Text = L.T("Chép địa chỉ"), FlatStyle = FlatStyle.Flat, Enabled = web != null };
        copy.SetBounds(194, 396, 170, 30);
        var clear = new Button { Text = L.T("Xoá file đã đưa lên web"), FlatStyle = FlatStyle.Flat, Enabled = web != null };
        clear.SetBounds(16, 432, 348, 30);
        var warning = new Label { Tag = "sub", TextAlign = ContentAlignment.MiddleCenter };
        warning.SetBounds(12, 476, 356, 72);
        Controls.AddRange(new Control[] { picture, help, always, renew, copy, clear, warning });
        ResumeLayout(false);
        PerformLayout();

        Func<string> webAddress = () => "http://" + address + ":" + WebShare.DefaultPort + "/" + web.Token + "/";
        Action draw = () =>
        {
            warning.Text = always.Checked
                ? L.T("Luôn bật: ai lấy được địa chỉ web đều gửi và tải được. Chỉ cho người bạn tin cậy quét, chỉ dùng ở mạng tin cậy.")
                : L.T("Chỉ cho người bạn tin cậy quét. Web không mã hoá. Đóng cửa sổ là ngắt web và tải app.");
            // PIN và mã web nằm sau dấu # nên không đi qua mạng khi mở trang đón
            var text = "http://" + address + ":" + Landing.DefaultPort + "/#p=" + pin() + (web != null ? "&w=" + web.Token : "");
            if (text == shown) return;
            shown = text;
            picture.Image = Qr.Draw(text, picture.Width);
        };
        always.CheckedChanged += delegate
        {
            save(always.Checked ? web.Token : null);
            draw();
        };
        renew.Click += delegate
        {
            web.Renew();
            if (always.Checked) save(web.Token);
            draw();
        };
        copy.Click += delegate
        {
            try { Clipboard.SetText(webAddress()); }
            catch (System.Runtime.InteropServices.ExternalException) { } // clipboard đang bị app khác giữ
        };
        clear.Click += delegate { web.Clear(); };
        timer.Tick += delegate
        {
            draw(); // PIN hoặc mã đổi thì vẽ lại
            help.Text = web != null && (DateTime.UtcNow - web.LastSeen).TotalSeconds < 8 ? L.T("Điện thoại đang mở trang web") : scan;
        };
        Load += delegate
        {
            Theme.Apply(this);
            draw();
            try { landing.Start(Landing.DefaultPort); }
            catch (SocketException e) { scan = help.Text = L.T("Không mở được trang ghép đôi: ") + e.Message; }
            timer.Start();
        };
        FormClosed += delegate
        {
            timer.Stop();
            landing.Dispose();
        };
    }
}
