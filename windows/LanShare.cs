using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

class LanShare : Form
{
    static readonly string Data = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanShare");
    static readonly string Config = Path.Combine(Data, "config.txt");
    static readonly string DefaultInbox = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "LanShare");

    // Số phút giữa hai lần tự đổi PIN; -1 = mỗi lần mở app
    static readonly int[] Intervals = { 0, -1, 10, 60, 1440 };
    static readonly string[] IntervalNames = { "Không tự đổi", "Mỗi lần mở app", "10 phút", "1 giờ", "1 ngày" };

    readonly TextBox host = new TextBox(), peerPin = new TextBox();
    readonly Label pinLabel = new Label(), folderLabel = new Label(), emptyLabel = new Label();
    readonly ComboBox rotate = new ComboBox(), themeBox = new ComboBox();
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly ComboBox saved = new ComboBox();
    Peers book;
    int theme;
    readonly ProgressBar bar = new ProgressBar();
    readonly ListBox log = new ListBox();
    readonly ListView files = new ListView();
    readonly ImageList thumbs = new ImageList();
    readonly Button firewall;
    readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer { Interval = 500 };
    readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 5000 };
    FileSystemWatcher watcher;
    volatile int pin;
    string inbox = DefaultInbox;
    int interval;
    DateTime pinSetAt, lastReceive;
    int receiving, listing;

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--firewall") Environment.Exit(Setup.ApplyFirewall());
        if (args.Length == 2 && args[0] == "--wait")
            try { Process.GetProcessById(int.Parse(args[1])).WaitForExit(10000); }
            catch (ArgumentException) { } // bản cũ đã thoát

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Theme.Use(SavedTheme());

        var asked = Path.Combine(Data, "setup-asked");
        if (!Setup.IsInstalled && !File.Exists(asked))
        {
            Directory.CreateDirectory(Data);
            File.WriteAllText(asked, "");
            var installed = Setup.Show(null);
            if (installed != null) { Process.Start(installed); return; }
        }
        Application.Run(new LanShare());
    }

    LanShare()
    {
        book = new Peers(Path.Combine(Data, "peers.txt"), Environment.MachineName);
        LoadConfig();
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "LanShare";
        Font = new Font("Segoe UI", 9.5f);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(940, 620);
        StartPosition = FormStartPosition.CenterScreen;

        // ----- Bên phải: file đã nhận -----
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 12) };
        var top = new Panel { Dock = DockStyle.Top, Size = new Size(604, 92) };
        Put(top, Caption("FILE ĐÃ NHẬN"), 0, 14, 200, 20);
        folderLabel.AutoEllipsis = true;
        folderLabel.Tag = "sub";
        Put(top, folderLabel, 0, 34, 604, 20);
        folderLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        var change = Flat("Chọn thư mục lưu...", false);
        var open = Flat("Mở thư mục", false);
        var view = Flat("Xem dạng danh sách", false);
        Put(top, change, 0, 56, 160, 30);
        Put(top, open, 168, 56, 110, 30);
        Put(top, view, 286, 56, 160, 30);

        files.Dock = DockStyle.Fill;
        files.BorderStyle = BorderStyle.None;
        files.LargeImageList = thumbs;
        files.Columns.Add("Tên", 320);
        files.Columns.Add("Dung lượng", 100, HorizontalAlignment.Right);
        files.Columns.Add("Ngày nhận", 140);
        emptyLabel.Text = "Chưa có file nào.\nFile nhận từ điện thoại sẽ hiện ở đây.";
        emptyLabel.TextAlign = ContentAlignment.MiddleCenter;
        emptyLabel.Tag = "empty";
        emptyLabel.Dock = DockStyle.Fill;
        right.Controls.Add(files);
        right.Controls.Add(emptyLabel);
        right.Controls.Add(top);

        // ----- Bên trái: máy này và gửi file -----
        var left = new Panel { Dock = DockStyle.Left, Size = new Size(312, 620), Tag = "card" };
        var logo = new PictureBox { Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom };
        Put(left, logo, 16, 14, 36, 36);
        Put(left, new Label { Text = "LanShare", Font = new Font("Segoe UI", 16, FontStyle.Bold) }, 60, 16, 200, 34);

        Put(left, Caption("MÁY NÀY"), 16, 66, 200, 20);
        var addresses = string.Join(" / ", LocalAddresses().Select(a => a.Address.ToString()).ToArray());
        Put(left, new Label { Text = addresses }, 16, 88, 280, 20);
        Put(left, Hint("PIN nhận file"), 16, 112, 200, 18);
        pinLabel.Font = new Font("Segoe UI", 24, FontStyle.Bold);
        pinLabel.Tag = "accent";
        Put(left, pinLabel, 12, 130, 190, 46);
        var newPin = Flat("Đổi PIN", false);
        Put(left, newPin, 208, 138, 88, 30);
        Put(left, Hint("Tự đổi PIN"), 16, 185, 100, 22);
        rotate.DropDownStyle = ComboBoxStyle.DropDownList;
        rotate.FlatStyle = FlatStyle.Flat;
        rotate.Items.AddRange(IntervalNames);
        rotate.SelectedIndex = Math.Max(0, Array.IndexOf(Intervals, interval));
        Put(left, rotate, 120, 181, 176, 26);

        Put(left, new Label { Tag = "line" }, 16, 220, 280, 1);
        Put(left, Caption("GỬI ĐẾN"), 16, 232, 200, 20);
        saved.DropDownStyle = ComboBoxStyle.DropDownList;
        saved.FlatStyle = FlatStyle.Flat;
        Put(left, saved, 16, 255, 216, 26);
        var forget = Flat("Quên", false);
        Put(left, forget, 238, 254, 58, 28);
        Put(left, Hint("IP máy nhận"), 16, 292, 100, 22);
        Put(left, host, 120, 289, 112, 26);
        var find = Flat("Tìm", false);
        Put(left, find, 238, 288, 58, 28);
        Put(left, Hint("PIN (lần đầu)"), 16, 326, 100, 22);
        Put(left, peerPin, 120, 323, 176, 26);
        var send = Flat("Chọn file để gửi", true);
        Put(left, send, 16, 358, 280, 38);
        var dropHint = Hint("hoặc kéo thả file vào cửa sổ này");
        dropHint.TextAlign = ContentAlignment.MiddleCenter;
        Put(left, dropHint, 16, 400, 280, 20);
        Put(left, bar, 16, 426, 280, 10);
        bar.Visible = false;
        log.BorderStyle = BorderStyle.None;
        log.HorizontalScrollbar = true;
        log.IntegralHeight = false;
        Put(left, log, 16, 444, 280, 78);
        log.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
        firewall = Flat("Tường lửa đang chặn - bấm để mở", false);
        firewall.Tag = "danger";
        firewall.Visible = false;
        Put(left, firewall, 16, 532, 280, 34);
        firewall.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        var setup = Flat("Cài đặt...", false);
        Put(left, setup, 16, 574, 132, 32);
        setup.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        themeBox.DropDownStyle = ComboBoxStyle.DropDownList;
        themeBox.FlatStyle = FlatStyle.Flat;
        themeBox.Items.AddRange(Theme.Names);
        themeBox.SelectedIndex = theme;
        Put(left, themeBox, 156, 577, 140, 28);
        themeBox.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        host.BorderStyle = peerPin.BorderStyle = BorderStyle.FixedSingle;

        // Windows không tô tối tiêu đề cột của ListView nên tự vẽ
        files.OwnerDraw = true;
        files.DrawItem += (s, e) => e.DrawDefault = true;
        files.DrawSubItem += (s, e) => e.DrawDefault = true;
        files.DrawColumnHeader += (s, e) =>
        {
            using (var back = new SolidBrush(Theme.Soft)) e.Graphics.FillRectangle(back, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, files.Font, Rectangle.Inflate(e.Bounds, -6, 0), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        };

        Controls.Add(right);
        Controls.Add(left);
        ResumeLayout(false);
        PerformLayout();
        MinimumSize = Size;

        float scale;
        using (var g = CreateGraphics()) scale = g.DpiX / 96f;
        thumbs.ColorDepth = ColorDepth.Depth32Bit;
        thumbs.ImageSize = new Size((int)(96 * scale), (int)(96 * scale));

        menu.Items.Add("Mở", null, delegate { OpenSelected(); });
        menu.Items.Add("Hiện trong thư mục", null, delegate
        {
            if (files.SelectedItems.Count > 0)
                Process.Start("explorer.exe", "/select,\"" + (string)files.SelectedItems[0].Tag + "\"");
        });
        menu.Items.Add("Gửi sang máy kia", null, delegate
        {
            SendFiles(files.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).ToArray());
        });
        files.ContextMenuStrip = menu;
        files.ItemActivate += delegate { OpenSelected(); };

        themeBox.SelectedIndexChanged += delegate
        {
            theme = themeBox.SelectedIndex;
            SaveConfig();
            ApplyTheme();
        };
        // Đổi theo khi Windows chuyển sáng/tối
        Microsoft.Win32.UserPreferenceChangedEventHandler system = (s, e) => Ui(() =>
        {
            bool was = Theme.Dark;
            Theme.Use(theme);
            if (was != Theme.Dark) ApplyTheme();
        });
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += system;
        FormClosed += delegate { Microsoft.Win32.SystemEvents.UserPreferenceChanged -= system; };

        newPin.Click += delegate { ChangePin("Đã đổi PIN"); };
        rotate.SelectedIndexChanged += delegate { interval = Intervals[rotate.SelectedIndex]; SaveConfig(); };
        find.Click += delegate { Run(Discover); };
        saved.SelectionChangeCommitted += delegate
        {
            var peer = saved.SelectedItem as Peer;
            host.Text = peer == null ? "" : peer.Ip;
            peerPin.Text = "";
        };
        forget.Click += delegate
        {
            var peer = saved.SelectedItem as Peer;
            if (peer != null && MessageBox.Show(this, "Quên " + peer.Name + "?\nHai máy sẽ phải nhập PIN lại.", "LanShare",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                book.Forget(peer.Id);
        };
        book.Changed += () => Ui(ShowPeers);
        ShowPeers();
        send.Click += delegate
        {
            using (var dialog = new OpenFileDialog { Multiselect = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) SendFiles(dialog.FileNames);
        };
        change.Click += delegate { ChooseFolder(); };
        open.Click += delegate { Directory.CreateDirectory(inbox); Process.Start("explorer.exe", "\"" + inbox + "\""); };
        view.Click += delegate
        {
            files.View = files.View == View.LargeIcon ? View.Details : View.LargeIcon;
            view.Text = files.View == View.LargeIcon ? "Xem dạng danh sách" : "Xem dạng lưới";
            if (files.View == View.Details) files.Columns[2].Width = -2; // lấp hết chiều ngang
        };
        setup.Click += delegate { RunSetup(); };
        firewall.Click += delegate
        {
            if (Setup.AllowFirewall(Application.ExecutablePath)) Say("Đã mở tường lửa cho LanShare");
            else Say("Chưa mở được tường lửa");
            Run(CheckFirewall);
        };

        // Nhận kéo thả trên mọi vùng của cửa sổ
        DropTarget(this);

        refresh.Tick += delegate { refresh.Stop(); ShowFiles(); };
        clock.Tick += delegate { RotateIfDue(); };
        Shown += delegate
        {
            ApplyTheme();
            Watch();
            ShowFiles();
            clock.Start();
            Run(Listen);
            Run(AnswerDiscovery);
            Run(CheckFirewall);
        };
        FormClosing += delegate { SaveConfig(); };
    }

    static void Put(Control parent, Control control, int x, int y, int width, int height)
    {
        control.SetBounds(x, y, width, height);
        parent.Controls.Add(control);
    }

    static Label Caption(string text)
    {
        return new Label { Text = text, Tag = "accent", Font = new Font("Segoe UI", 9, FontStyle.Bold) };
    }

    static Label Hint(string text) { return new Label { Text = text, Tag = "sub" }; }

    void ApplyTheme()
    {
        Theme.Use(theme);
        Theme.Apply(this);
        Theme.Apply(menu);
        if (IsHandleCreated && watcher != null) ShowFiles(); // vẽ lại ảnh thu nhỏ trên nền mới
    }

    static int SavedTheme()
    {
        int value = 0;
        if (File.Exists(Config))
        {
            var lines = File.ReadAllLines(Config);
            if (lines.Length > 6) int.TryParse(lines[6], out value);
        }
        return value >= 0 && value < Theme.Names.Length ? value : 0;
    }

    static Button Flat(string text, bool filled)
    {
        var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
        button.FlatAppearance.BorderSize = 0;
        if (filled) button.Tag = "fill";
        if (filled) button.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        return button;
    }

    void DropTarget(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        control.DragDrop += (s, e) => SendFiles((string[])e.Data.GetData(DataFormats.FileDrop));
        foreach (Control child in control.Controls) DropTarget(child);
    }

    // ----- Cấu hình và PIN -----

    void LoadConfig()
    {
        var lines = File.Exists(Config) ? File.ReadAllLines(Config) : new string[0];
        Func<int, string> line = i => i < lines.Length ? lines[i] : "";
        int saved;
        long ticks;
        pin = int.TryParse(line(0), out saved) ? saved : 0;
        host.Text = line(1);
        if (line(3).Length > 0) inbox = line(3);
        if (int.TryParse(line(4), out saved)) interval = saved;
        theme = SavedTheme();
        pinSetAt = long.TryParse(line(5), out ticks) ? new DateTime(ticks, DateTimeKind.Utc) : DateTime.UtcNow;
        if (pin == 0 || interval == -1 || Due()) { pin = RandomPin(); pinSetAt = DateTime.UtcNow; }
        pinLabel.Text = Spaced(pin);
        folderLabel.Text = inbox;
        SaveConfig();
    }

    void SaveConfig()
    {
        Directory.CreateDirectory(Data);
        File.WriteAllLines(Config, new[] { pin.ToString(), host.Text.Trim(), "", inbox,
            interval.ToString(), pinSetAt.Ticks.ToString(), theme.ToString() });
    }

    static int RandomPin()
    {
        var random = new byte[4];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(random);
        return (int)(BitConverter.ToUInt32(random, 0) % 900000) + 100000;
    }

    static string Spaced(int code) { return code.ToString().Insert(3, " "); }

    bool Due() { return interval > 0 && DateTime.UtcNow - pinSetAt >= TimeSpan.FromMinutes(interval); }

    void ChangePin(string message)
    {
        pin = RandomPin();
        pinSetAt = DateTime.UtcNow;
        Proto.ResetFails();
        pinLabel.Text = Spaced(pin);
        SaveConfig();
        Say(message);
    }

    void RotateIfDue()
    {
        // Không đổi giữa chừng một loạt file đang nhận
        if (Due() && receiving == 0 && DateTime.UtcNow - lastReceive > TimeSpan.FromMinutes(1))
            ChangePin("PIN đã tự đổi");
    }

    void ShowPeers()
    {
        saved.Items.Clear();
        saved.Items.Add("Thiết bị mới...");
        saved.SelectedIndex = 0;
        foreach (var peer in book.All())
        {
            saved.Items.Add(peer);
            if (peer.Ip == host.Text.Trim()) saved.SelectedItem = peer;
        }
    }

    // ----- Thư mục và danh sách file -----

    void ChooseFolder()
    {
        using (var dialog = new FolderBrowserDialog
        {
            Description = "Chọn nơi lưu file nhận được (bấm \"Make New Folder\" để tạo thư mục mới)",
            ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(inbox) ? inbox : ""
        })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            inbox = dialog.SelectedPath;
        }
        folderLabel.Text = inbox;
        SaveConfig();
        Watch();
        ShowFiles();
    }

    void Watch()
    {
        if (watcher != null) watcher.Dispose();
        watcher = null;
        try
        {
            Directory.CreateDirectory(inbox);
            watcher = new FileSystemWatcher(inbox) { SynchronizingObject = this };
            FileSystemEventHandler changed = delegate { refresh.Stop(); refresh.Start(); };
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Renamed += delegate { refresh.Stop(); refresh.Start(); };
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) { Say("Không mở được thư mục lưu: " + e.Message); }
    }

    void ShowFiles()
    {
        List<FileInfo> found;
        try
        {
            found = new DirectoryInfo(inbox).GetFiles()
                .Where(f => f.Extension != ".part" && (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .OrderByDescending(f => f.CreationTimeUtc).Take(500).ToList();
        }
        catch (Exception) { found = new List<FileInfo>(); }

        int load = ++listing;
        files.BeginUpdate();
        files.Items.Clear();
        thumbs.Images.Clear();
        thumbs.Images.Add(new Bitmap(thumbs.ImageSize.Width, thumbs.ImageSize.Height));
        foreach (var file in found)
        {
            var item = new ListViewItem(file.Name, 0) { Tag = file.FullName };
            item.SubItems.Add(Readable(file.Length));
            item.SubItems.Add(file.CreationTime.ToString("dd/MM/yyyy HH:mm"));
            files.Items.Add(item);
        }
        files.EndUpdate();
        emptyLabel.Visible = found.Count == 0;
        files.Visible = found.Count > 0;

        // Ảnh thu nhỏ lấy từ Windows, tải ở luồng riêng cho khỏi đơ
        var size = thumbs.ImageSize;
        var loader = new Thread(() =>
        {
            for (int i = 0; i < found.Count && load == listing; i++)
            {
                var image = Shell.Thumbnail(found[i].FullName, size, Theme.Field);
                if (image == null) continue;
                int index = i;
                Ui(() =>
                {
                    if (load != listing) return;
                    thumbs.Images.Add(image);
                    files.Items[index].ImageIndex = thumbs.Images.Count - 1;
                });
            }
        }) { IsBackground = true };
        loader.SetApartmentState(ApartmentState.STA);
        loader.Start();
    }

    static string Readable(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1048576.0).ToString("0.#") + " MB";
        return (bytes / 1073741824.0).ToString("0.##") + " GB";
    }

    void OpenSelected()
    {
        if (files.SelectedItems.Count == 0) return;
        var path = (string)files.SelectedItems[0].Tag;
        // File do máy khác gửi tới: hỏi trước khi chạy chương trình
        var risky = new[] { ".exe", ".msi", ".bat", ".cmd", ".com", ".scr", ".ps1", ".vbs", ".js", ".hta", ".jar", ".reg", ".lnk" };
        if (risky.Contains(Path.GetExtension(path).ToLowerInvariant())
            && MessageBox.Show(this, "Đây là file chạy được. Chỉ mở nếu bạn chắc chắn nó an toàn.\n\nVẫn mở?",
                "LanShare", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        try { Process.Start(path); }
        catch (Exception e) { Say("Không mở được: " + e.Message); }
    }

    // ----- Cài đặt và tường lửa -----

    void RunSetup()
    {
        SaveConfig();
        var installed = Setup.Show(this);
        if (installed != null)
        {
            Process.Start(installed, "--wait " + Process.GetCurrentProcess().Id);
            Close();
            return;
        }
        Run(CheckFirewall);
    }

    void CheckFirewall()
    {
        bool allowed = Setup.FirewallAllowed(Application.ExecutablePath);
        Ui(() => firewall.Visible = !allowed);
    }

    // ----- Mạng -----

    static void Run(Action action) { new Thread(() => action()) { IsBackground = true }.Start(); }

    void Ui(Action action) { if (!IsDisposed) try { BeginInvoke(action); } catch (InvalidOperationException) { } }

    void Say(string text) { Ui(() => { log.Items.Add(DateTime.Now.ToString("HH:mm  ") + text); log.TopIndex = log.Items.Count - 1; }); }

    void Progress(int percent) { Ui(() => { bar.Value = percent; bar.Visible = percent < 100; }); }

    void SendFiles(string[] paths)
    {
        var target = host.Text.Trim();
        var typed = peerPin.Text.Replace(" ", "");
        int code = 0; // 0 = dùng khoá đã ghép đôi
        if (target.Length == 0 || (typed.Length > 0 && !int.TryParse(typed, out code)))
        {
            Say("Chọn thiết bị đã lưu, hoặc nhập IP và PIN của máy nhận");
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
                    Proto.Send(target, Proto.TcpPort, code, path, book, Progress);
                    Ui(() => peerPin.Text = ""); // đã ghép đôi, không cần PIN nữa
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
                    Interlocked.Increment(ref receiving);
                    try { Say("Đã nhận " + Path.GetFileName(Proto.Receive(client, pin, inbox, book, Progress))); }
                    catch (Exception e) { Say("Lỗi: " + e.Message); }
                    finally
                    {
                        lastReceive = DateTime.UtcNow;
                        Interlocked.Decrement(ref receiving);
                    }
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
                var reply = Encoding.UTF8.GetBytes("LANSHARE!" + book.MyId + Environment.MachineName);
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
        string preferred = null;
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
                        if (text.StartsWith("LANSHARE!") && text.Length >= 41 && !from.Address.Equals(local.Address))
                        {
                            var ipText = from.Address.ToString();
                            found[ipText] = text.Substring(41);
                            var id = text.Substring(9, 32);
                            book.Seen(id, text.Substring(41), ipText); // máy đã lưu đổi IP thì cập nhật
                            if (book.Key(id) != null) preferred = ipText;
                        }
                    }
                }
            }
            catch (SocketException) { } // hết thời gian chờ
        }
        foreach (var device in found) Say("Thấy " + device.Value + " (" + device.Key + ")");
        if (found.Count == 0) Say("Không thấy máy nào. Hãy mở app bên kia.");
        else Ui(() => { host.Text = preferred ?? found.Keys.First(); ShowPeers(); });
    }
}
