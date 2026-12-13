using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;

class LanShare : Form
{
    static readonly string Inbox = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "LanShare");
    static readonly string Config = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanShare", "config.txt");

    readonly TextBox host = new TextBox(), peerPin = new TextBox();
    readonly ProgressBar bar = new ProgressBar();
    readonly ListBox log = new ListBox();
    int pin;

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.Run(new LanShare());
    }

    LanShare()
    {
        LoadConfig();
        Text = "LanShare";
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(420, 400);
        AllowDrop = true;

        Add(new Label { Text = "Máy này:  " + string.Join(" / ", LocalAddresses().Select(a => a.Address.ToString()).ToArray())
            + "\nPIN nhận file:  " + pin }, 12, 10, 396, 44);
        Add(new Label { Text = "IP máy nhận" }, 12, 66, 100, 24);
        Add(host, 115, 62, 200, 26);
        var find = new Button { Text = "Tìm" };
        Add(find, 325, 61, 83, 29);
        Add(new Label { Text = "PIN máy nhận" }, 12, 100, 100, 24);
        Add(peerPin, 115, 96, 200, 26);
        var send = new Button { Text = "Chọn file để gửi (hoặc kéo thả vào đây)" };
        Add(send, 12, 132, 396, 36);
        Add(bar, 12, 176, 396, 14);
        log.HorizontalScrollbar = true;
        Add(log, 12, 198, 396, 154);
        var open = new Button { Text = "Mở thư mục file đã nhận" };
        Add(open, 12, 356, 396, 32);

        find.Click += delegate { Run(Discover); };
        send.Click += delegate
        {
            using (var dialog = new OpenFileDialog { Multiselect = true })
                if (dialog.ShowDialog() == DialogResult.OK) SendFiles(dialog.FileNames);
        };
        open.Click += delegate { Directory.CreateDirectory(Inbox); Process.Start("explorer.exe", Inbox); };
        DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        DragDrop += (s, e) => SendFiles((string[])e.Data.GetData(DataFormats.FileDrop));
        Shown += delegate { Run(Listen); Run(AnswerDiscovery); };
        FormClosing += delegate { SaveConfig(); };
    }

    void Add(Control control, int x, int y, int width, int height)
    {
        control.SetBounds(x, y, width, height);
        Controls.Add(control);
    }

    void LoadConfig()
    {
        var lines = File.Exists(Config) ? File.ReadAllLines(Config) : new string[0];
        if (lines.Length < 1 || !int.TryParse(lines[0], out pin))
        {
            var random = new byte[4];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(random);
            pin = (int)(BitConverter.ToUInt32(random, 0) % 900000) + 100000;
        }
        if (lines.Length > 1) host.Text = lines[1];
        if (lines.Length > 2) peerPin.Text = lines[2];
        SaveConfig();
    }

    void SaveConfig()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Config));
        File.WriteAllLines(Config, new[] { pin.ToString(), host.Text.Trim(), peerPin.Text.Trim() });
    }

    static void Run(Action action) { new Thread(() => action()) { IsBackground = true }.Start(); }

    void Ui(Action action) { if (!IsDisposed) try { BeginInvoke(action); } catch (InvalidOperationException) { } }

    void Say(string text) { Ui(() => { log.Items.Add(DateTime.Now.ToString("HH:mm:ss  ") + text); log.TopIndex = log.Items.Count - 1; }); }

    void Progress(int percent) { Ui(() => bar.Value = percent); }

    void SendFiles(string[] paths)
    {
        var target = host.Text.Trim();
        int code;
        if (target.Length == 0 || !int.TryParse(peerPin.Text.Trim(), out code))
        {
            Say("Nhập IP và PIN của máy nhận trước");
            return;
        }
        SaveConfig();
        Run(() =>
        {
            foreach (var path in paths.Where(File.Exists))
            {
                try
                {
                    Say("Đang gửi " + Path.GetFileName(path));
                    Proto.Send(target, Proto.TcpPort, code, path, Progress);
                    Say("Đã gửi " + Path.GetFileName(path));
                }
                catch (Exception e) { Say("Lỗi: " + e.Message); break; }
            }
        });
    }

    void Listen()
    {
        try
        {
            var listener = new TcpListener(IPAddress.Any, Proto.TcpPort);
            listener.Start();
            while (true)
            {
                var client = listener.AcceptTcpClient();
                Run(() =>
                {
                    try { Say("Đã nhận " + Path.GetFileName(Proto.Receive(client, pin, Inbox, Progress))); }
                    catch (Exception e) { Say("Lỗi: " + e.Message); }
                });
            }
        }
        catch (Exception e) { Say("Không nhận file được: " + e.Message); }
    }

    static List<UnicastIPAddressInformation> LocalAddresses()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && n.GetIPProperties().GatewayAddresses.Count > 0)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .ToList();
    }

    void AnswerDiscovery()
    {
        try
        {
            var udp = new UdpClient(Proto.UdpPort);
            IgnoreReset(udp);
            while (true)
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                if (Encoding.UTF8.GetString(udp.Receive(ref from)) != "LANSHARE?") continue;
                var reply = Encoding.UTF8.GetBytes("LANSHARE!" + Environment.MachineName);
                udp.Send(reply, reply.Length, from);
            }
        }
        catch (SocketException e) { Say("Máy khác sẽ không tự tìm thấy máy này: " + e.Message); }
    }

    // Windows báo lỗi ở Receive khi một máy từ chối gói UDP đã gửi; tắt đi để không đứt vòng lặp
    static void IgnoreReset(UdpClient udp) { udp.Client.IOControl(-1744830452, new byte[] { 0 }, null); }

    void Discover()
    {
        Say("Đang tìm...");
        var found = new Dictionary<string, string>();
        var question = Encoding.UTF8.GetBytes("LANSHARE?");
        foreach (var local in LocalAddresses())
        {
            try
            {
                using (var udp = new UdpClient(new IPEndPoint(local.Address, 0)))
                {
                    IgnoreReset(udp);
                    udp.EnableBroadcast = true;
                    udp.Client.ReceiveTimeout = 1500;
                    var ip = local.Address.GetAddressBytes();
                    var mask = local.IPv4Mask.GetAddressBytes();
                    var broadcast = new IPAddress(ip.Select((b, i) => (byte)(b | ~mask[i])).ToArray());
                    udp.Send(question, question.Length, new IPEndPoint(broadcast, Proto.UdpPort));
                    // Có router không chuyển broadcast giữa LAN và Wi-Fi: hỏi thêm từng địa chỉ trong dải /24
                    for (int i = 1; i < 255; i++)
                    {
                        var one = new IPAddress(new byte[] { ip[0], ip[1], ip[2], (byte)i });
                        try { udp.Send(question, question.Length, new IPEndPoint(one, Proto.UdpPort)); }
                        catch (SocketException) { }
                    }
                    while (true)
                    {
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        var text = Encoding.UTF8.GetString(udp.Receive(ref from));
                        if (text.StartsWith("LANSHARE!") && !from.Address.Equals(local.Address))
                            found[from.Address.ToString()] = text.Substring(9);
                    }
                }
            }
            catch (SocketException) { } // hết thời gian chờ
        }
        foreach (var device in found) Say("Thấy " + device.Value + " (" + device.Key + ")");
        if (found.Count == 0) Say("Không thấy máy nào. Hãy mở app bên kia, hoặc nhập IP bằng tay.");
        else Ui(() => host.Text = found.Keys.First());
    }
}
