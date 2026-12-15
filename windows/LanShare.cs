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
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("6.8.0.0")]
[assembly: System.Reflection.AssemblyTitle("LanShare")]

class LanShare : Form
{
    public const string Version = "6.8";
    const int HotkeyId = 1, WmHotkey = 0x0312;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr window, int id, int modifiers, int key);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr window, int id);

    static readonly string Data = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanShare");
    static readonly string Config = Path.Combine(Data, "config.txt");
    static readonly string DefaultInbox = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "LanShare");

    // Số phút giữa hai lần tự đổi PIN; -1 = mỗi lần mở app
    static readonly int[] Intervals = { 0, -1, 10, 60, 1440 };
    static readonly string[] IntervalNames = { "Không tự đổi", "Mỗi lần mở app", "10 phút", "1 giờ", "1 ngày" };

    // Một mục chờ gửi: file (Path) hoặc đoạn văn bản (Text)
    class Outgoing
    {
        public string Path, Name;
        public byte[] Text;
        public long Size, Modified;
    }

    readonly TextBox host = new TextBox(), peerPin = new TextBox();
    readonly Label pinLabel = new Label(), folderLabel = new Label(), emptyLabel = new Label(), status = new Label();
    readonly ComboBox rotate = new ComboBox(), themeBox = new ComboBox(), saved = new ComboBox();
    readonly ContextMenuStrip menu = new ContextMenuStrip(), trayMenu = new ContextMenuStrip();
    readonly ProgressBar bar = new ProgressBar();
    readonly ListBox log = new ListBox();
    readonly ListView files = new ListView();
    readonly ImageList thumbs = new ImageList();
    readonly NotifyIcon notify = new NotifyIcon();
    readonly Button firewall, cancel;
    readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer { Interval = 500 };
    readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 5000 };
    readonly List<Job> jobs = new List<Job>();
    readonly object sending = new object();
    readonly string[] startFiles;
    Peers book;
    PasteBox pasteBox;
    PairBox pairBox;
    WebBox webBox;
    WebShare web;
    bool webPicked;     // đã tự chọn iPhone làm đích trong lần bật trang này chưa
    string beforeIPhone = ""; // đích trước đó, để trả lại khi tắt trang
    const string IPhone = "iPhone";          // "địa chỉ" của đích gửi là trang web
    const string IPhoneItem = "iPhone (web)"; // tên trong danh sách thiết bị
    static readonly string WebFlag = Path.Combine(Data, "web-token"); // có file này là "luôn bật"
    System.Threading.Timer looseTimer;
    int looseFiles;
    string loosePath;
    BrowseForm browse;
    readonly List<string> queued = new List<string>();
    readonly System.Windows.Forms.Timer gather = new System.Windows.Forms.Timer { Interval = 800 };
    readonly Dictionary<string, bool> approved = new Dictionary<string, bool>();
    readonly object asking = new object();
    FileSystemWatcher watcher;
    volatile int pin;
    string inbox = DefaultInbox;
    int interval, theme;
    DateTime pinSetAt, lastReceive;
    int receiving, listing;
    bool startHidden, started, quitting, toldTray;

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--firewall") Environment.Exit(Setup.ApplyFirewall());
        if (args.Length == 1 && args[0] == "--unfirewall") Environment.Exit(Setup.RemoveFirewall());
        if (args.Length == 1 && args[0] == "--uninstall")
        {
            // Gỡ từ danh sách ứng dụng của Windows: thoát bản đang chạy trước
            if (!Instance.Acquire()) { Instance.Ask("quit"); if (!Instance.Wait()) return; }
            Application.EnableVisualStyles();
            Setup.Uninstall();
            return;
        }
        if (args.Length == 2 && args[0] == "--wait")
            try { Process.GetProcessById(int.Parse(args[1])).WaitForExit(10000); }
            catch (ArgumentException) { } // bản cũ đã thoát

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Theme.Use(SavedTheme());

        bool tray = args.Contains("--tray");
        var paths = args.Where(a => File.Exists(a) || Directory.Exists(a)).Select(Path.GetFullPath).ToArray();
        if (!Instance.Acquire())
        {
            if (paths.Length > 0) { Instance.Ask(new[] { "send" }.Concat(paths).ToArray()); return; }
            if (tray) return;
            var running = Instance.Ask("who");
            if (running == null || string.Equals(running, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                Instance.Ask("show");
                return;
            }
            if (MessageBox.Show(L.T("Một bản LanShare khác đang chạy:\n") + running + L.T("\n\nThoát bản đó và mở bản này?"),
                    "LanShare", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Instance.Ask("quit");
            if (!Instance.Wait()) return;
        }

        var asked = Path.Combine(Data, "setup-asked");
        if (!tray && !Setup.IsInstalled && !File.Exists(asked))
        {
            Directory.CreateDirectory(Data);
            File.WriteAllText(asked, "");
            var installed = Setup.Show(null);
            if (installed != null) { Process.Start(installed, "--wait " + Process.GetCurrentProcess().Id); return; }
        }
        Application.Run(new LanShare(tray, paths));
    }

    LanShare(bool hidden, string[] paths)
    {
        startHidden = hidden;
        startFiles = paths;
        book = new Peers(Path.Combine(Data, "peers.txt"), Environment.MachineName);
        LoadConfig();
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "LanShare";
        Font = new Font("Segoe UI", 9.5f);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(940, 660);
        StartPosition = FormStartPosition.CenterScreen;

        // ----- Bên phải: file đã nhận -----
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 12) };
        var top = new Panel { Dock = DockStyle.Top, Size = new Size(604, 92) };
        Put(top, Caption(L.T("FILE ĐÃ NHẬN")), 0, 14, 200, 20);
        folderLabel.AutoEllipsis = true;
        folderLabel.Tag = "sub";
        Put(top, folderLabel, 0, 34, 604, 20);
        folderLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        var change = Flat(L.T("Chọn thư mục lưu..."), false);
        var open = Flat(L.T("Mở thư mục"), false);
        var view = Flat(L.T("Xem dạng danh sách"), false);
        Put(top, change, 0, 56, 160, 30);
        Put(top, open, 168, 56, 110, 30);
        Put(top, view, 286, 56, 160, 30);
        var browsePhone = Flat(L.T("Duyệt điện thoại"), false);
        Put(top, browsePhone, 454, 56, 140, 30);

        files.Dock = DockStyle.Fill;
        files.BorderStyle = BorderStyle.None;
        files.LargeImageList = thumbs;
        files.Columns.Add(L.T("Tên"), 320);
        files.Columns.Add(L.T("Dung lượng"), 100, HorizontalAlignment.Right);
        files.Columns.Add(L.T("Ngày nhận"), 140);
        emptyLabel.Text = L.T("Chưa có file nào.\nFile nhận từ điện thoại sẽ hiện ở đây.");
        emptyLabel.TextAlign = ContentAlignment.MiddleCenter;
        emptyLabel.Tag = "empty";
        emptyLabel.Dock = DockStyle.Fill;
        right.Controls.Add(files);
        right.Controls.Add(emptyLabel);
        right.Controls.Add(top);

        // ----- Bên trái: máy này và gửi -----
        var left = new Panel { Dock = DockStyle.Left, Size = new Size(312, 660), Tag = "card" };
        var logo = new PictureBox { Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom };
        Put(left, logo, 16, 14, 36, 36);
        Put(left, new Label { Text = "LanShare", Font = new Font("Segoe UI", 16, FontStyle.Bold) }, 60, 16, 118, 34);
        Put(left, Hint("v" + Version), 180, 27, 46, 20);
        var iphone = Flat("iPhone", false);
        Put(left, iphone, 228, 18, 68, 30);

        Put(left, Caption(L.T("MÁY NÀY")), 16, 66, 200, 20);
        var addresses = string.Join(" / ", LocalAddresses().Select(a => a.Address.ToString()).ToArray());
        Put(left, new Label { Text = addresses }, 16, 88, 280, 20);
        Put(left, Hint(L.T("PIN nhận file")), 16, 112, 200, 18);
        pinLabel.Font = new Font("Segoe UI", 24, FontStyle.Bold);
        pinLabel.Tag = "accent";
        Put(left, pinLabel, 12, 130, 190, 46);
        var pair = Flat(L.T("Mã QR"), false);
        Put(left, pair, 208, 104, 88, 30);
        var newPin = Flat(L.T("Đổi PIN"), false);
        Put(left, newPin, 208, 138, 88, 30);
        Put(left, Hint(L.T("Tự đổi PIN")), 16, 185, 100, 22);
        rotate.DropDownStyle = ComboBoxStyle.DropDownList;
        rotate.FlatStyle = FlatStyle.Flat;
        rotate.Items.AddRange(IntervalNames.Select(n => L.T(n)).ToArray());
        rotate.SelectedIndex = Math.Max(0, Array.IndexOf(Intervals, interval));
        Put(left, rotate, 120, 181, 176, 26);

        Put(left, new Label { Tag = "line" }, 16, 220, 280, 1);
        Put(left, Caption(L.T("GỬI ĐẾN")), 16, 232, 200, 20);
        saved.DropDownStyle = ComboBoxStyle.DropDownList;
        saved.FlatStyle = FlatStyle.Flat;
        Put(left, saved, 16, 255, 216, 26);
        var forget = Flat(L.T("Quên"), false);
        Put(left, forget, 238, 254, 58, 28);
        Put(left, Hint(L.T("IP máy nhận")), 16, 292, 100, 22);
        Put(left, host, 120, 289, 112, 26);
        var find = Flat(L.T("Tìm"), false);
        Put(left, find, 238, 288, 58, 28);
        Put(left, Hint(L.T("PIN (lần đầu)")), 16, 326, 100, 22);
        Put(left, peerPin, 120, 323, 176, 26);
        var send = Flat(L.T("Chọn file để gửi"), true);
        Put(left, send, 16, 358, 280, 38);
        var sendFolder = Flat(L.T("Gửi thư mục"), false);
        var sendClipboard = Flat(L.T("Dán để gửi"), false);
        Put(left, sendFolder, 16, 402, 136, 30);
        Put(left, sendClipboard, 160, 402, 136, 30);
        status.Tag = "sub";
        status.AutoEllipsis = true;
        status.Text = L.T("Kéo thả file hoặc thư mục vào đây");
        Put(left, status, 16, 444, 220, 20);
        cancel = Flat(L.T("Huỷ"), false);
        cancel.Visible = false;
        Put(left, cancel, 240, 440, 56, 28);
        Put(left, bar, 16, 472, 280, 8);
        bar.Visible = false;
        log.BorderStyle = BorderStyle.None;
        log.HorizontalScrollbar = true;
        log.IntegralHeight = false;
        Put(left, log, 16, 486, 280, 76);
        log.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
        firewall = Flat(L.T("Tường lửa đang chặn - bấm để mở"), false);
        firewall.Tag = "danger";
        firewall.Visible = false;
        Put(left, firewall, 16, 572, 280, 34);
        firewall.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        var setup = Flat(L.T("Cài đặt..."), false);
        Put(left, setup, 16, 614, 132, 32);
        setup.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        themeBox.DropDownStyle = ComboBoxStyle.DropDownList;
        themeBox.FlatStyle = FlatStyle.Flat;
        themeBox.Items.AddRange(Theme.Names);
        themeBox.SelectedIndex = theme;
        Put(left, themeBox, 156, 617, 140, 28);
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

        menu.Items.Add(L.T("Mở"), null, delegate { OpenSelected(); });
        menu.Items.Add(L.T("Hiện trong thư mục"), null, delegate
        {
            if (files.SelectedItems.Count > 0)
                Process.Start("explorer.exe", "/select,\"" + (string)files.SelectedItems[0].Tag + "\"");
        });
        menu.Items.Add(L.T("Gửi tới điện thoại"), null, delegate
        {
            SendPaths(files.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).ToArray());
        });
        files.ContextMenuStrip = menu;
        files.ItemActivate += delegate { OpenSelected(); };

        trayMenu.Items.Add(L.T("Mở LanShare"), null, delegate { ShowWindow(); });
        trayMenu.Items.Add(L.T("Dán để gửi"), null, delegate { ShowWindow(); OpenPasteBox(); });
        trayMenu.Items.Add("iPhone (Safari)", null, delegate { ShowWeb(); });
        trayMenu.Items.Add(L.T("Thoát"), null, delegate { Quit(); });
        notify.Icon = Icon;
        notify.Text = "LanShare";
        notify.ContextMenuStrip = trayMenu;
        notify.DoubleClick += delegate { ShowWindow(); };
        notify.BalloonTipClicked += delegate { if (balloonClick != null) balloonClick(); else ShowWindow(); };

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
        FormClosed += delegate
        {
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= system;
            notify.Dispose();
        };

        newPin.Click += delegate { ChangePin(L.T("Đã đổi PIN")); };
        rotate.SelectedIndexChanged += delegate { interval = Intervals[rotate.SelectedIndex]; SaveConfig(); };
        find.Click += delegate { Run(Discover); };
        saved.SelectionChangeCommitted += delegate
        {
            var peer = saved.SelectedItem as Peer;
            host.Text = peer != null ? peer.Ip : (saved.SelectedItem as string) == IPhoneItem ? IPhone : "";
            peerPin.Text = "";
            SaveConfig();
        };
        forget.Click += delegate
        {
            var peer = saved.SelectedItem as Peer;
            if (peer != null && MessageBox.Show(this, L.T("Quên ") + peer.Name + L.T("?\nHai máy sẽ phải nhập PIN lại."), "LanShare",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                book.Forget(peer.Id);
        };
        book.Changed += () => Ui(ShowPeers);
        ShowPeers();
        send.Click += delegate
        {
            using (var dialog = new OpenFileDialog { Multiselect = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) SendPaths(dialog.FileNames);
        };
        sendFolder.Click += delegate
        {
            using (var dialog = new FolderBrowserDialog { Description = L.T("Chọn thư mục để gửi"), ShowNewFolderButton = false })
                if (dialog.ShowDialog(this) == DialogResult.OK) SendPaths(new[] { dialog.SelectedPath });
        };
        sendClipboard.Click += delegate { OpenPasteBox(); };
        cancel.Click += delegate { lock (jobs) foreach (var job in jobs) job.Cancel(); };
        change.Click += delegate { ChooseFolder(); };
        open.Click += delegate { Directory.CreateDirectory(inbox); Process.Start("explorer.exe", "\"" + inbox + "\""); };
        view.Click += delegate
        {
            files.View = files.View == View.LargeIcon ? View.Details : View.LargeIcon;
            view.Text = files.View == View.LargeIcon ? L.T("Xem dạng danh sách") : L.T("Xem dạng lưới");
            if (files.View == View.Details) files.Columns[2].Width = -2; // lấp hết chiều ngang
        };
        setup.Click += delegate { RunSetup(); };
        pair.Click += delegate { ShowPairing(); };
        iphone.Click += delegate { ShowWeb(); };
        browsePhone.Click += delegate { ShowBrowse(); };
        firewall.Click += delegate
        {
            if (Setup.AllowFirewall(Application.ExecutablePath)) Say(L.T("Đã mở tường lửa cho LanShare"));
            else Say(L.T("Chưa mở được tường lửa"));
            Run(CheckFirewall);
        };

        // Nhận kéo thả trên mọi vùng của cửa sổ
        DropTarget(this);

        refresh.Tick += delegate { refresh.Stop(); ShowFiles(); };
        gather.Tick += delegate
        {
            gather.Stop();
            var batch = queued.Distinct().ToArray();
            queued.Clear();
            ShowWindow();
            SendPaths(batch);
        };
        clock.Tick += delegate { RotateIfDue(); };
        Shown += delegate { Start(); };
        FormClosing += (s, e) =>
        {
            SaveConfig();
            // Bấm X chỉ thu xuống khay để vẫn nhận được file
            if (!quitting && e.CloseReason == CloseReason.UserClosing && Setup.Background)
            {
                e.Cancel = true;
                Hide();
                balloonClick = null;
                if (!toldTray) notify.ShowBalloonTip(3000, L.T("LanShare vẫn đang chạy"), L.T("Bấm đúp biểu tượng ở khay để mở lại."), ToolTipIcon.Info);
                toldTray = true;
            }
        };
    }

    // Khi khởi động cùng Windows thì nằm ở khay, không hiện cửa sổ
    protected override void SetVisibleCore(bool value)
    {
        if (startHidden)
        {
            startHidden = false;
            if (!IsHandleCreated) CreateHandle();
            Start();
            value = false;
        }
        base.SetVisibleCore(value);
    }

    void Start()
    {
        if (started) return;
        started = true;
        notify.Visible = true;
        ApplyTheme();
        Watch();
        ShowFiles();
        clock.Start();
        Run(Listen);
        Run(AnswerDiscovery);
        Run(CheckFirewall);
        Instance.Serve(Command);
        RegisterShortcut();
        Run(AddContextMenu);
        Run(DropOldParts);
        try { Directory.Delete(WebCopies, true); } // bản chép tạm của lần chạy trước
        catch (Exception) { }
        if (File.Exists(WebFlag)) EnsureWeb();
        if (startFiles.Length > 0) Queue(startFiles);
    }

    // Lệnh từ bản LanShare mở sau (ví dụ menu chuột phải > Send to)
    string Command(List<string> lines)
    {
        if (lines[0] == "show") Ui(ShowWindow);
        else if (lines[0] == "quit") Ui(Quit);
        else if (lines[0] == "send")
        {
            var paths = lines.Skip(1).ToArray();
            Ui(() => Queue(paths));
        }
        return Application.ExecutablePath;
    }

    void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    void Quit()
    {
        quitting = true;
        notify.Visible = false;
        Close();
        Application.Exit();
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

    static Button Flat(string text, bool filled)
    {
        var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, UseMnemonic = false };
        button.FlatAppearance.BorderSize = 0;
        if (filled) button.Tag = "fill";
        if (filled) button.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        return button;
    }

    void DropTarget(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        control.DragDrop += (s, e) => SendPaths((string[])e.Data.GetData(DataFormats.FileDrop));
        foreach (Control child in control.Controls) DropTarget(child);
    }

    void ApplyTheme()
    {
        Theme.Use(theme);
        Theme.Apply(this);
        Theme.Apply(menu);
        Theme.Apply(trayMenu);
        if (watcher != null) ShowFiles(); // vẽ lại ảnh thu nhỏ trên nền mới
    }

    // ----- Cấu hình và PIN -----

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

    void LoadConfig()
    {
        var lines = File.Exists(Config) ? File.ReadAllLines(Config) : new string[0];
        Func<int, string> line = i => i < lines.Length ? lines[i] : "";
        int number;
        long ticks;
        pin = int.TryParse(line(0), out number) ? number : 0;
        host.Text = line(1);
        if (line(3).Length > 0) inbox = line(3);
        if (int.TryParse(line(4), out number)) interval = number;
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
            ChangePin(L.T("PIN đã tự đổi"));
    }

    void ShowPeers()
    {
        saved.Items.Clear();
        saved.Items.Add(L.T("Thiết bị mới..."));
        saved.SelectedIndex = 0;
        foreach (var peer in book.All())
        {
            saved.Items.Add(peer);
            if (peer.Ip == host.Text.Trim()) saved.SelectedItem = peer;
        }
        if (web != null)
        {
            saved.Items.Add(IPhoneItem);
            if (host.Text.Trim() == IPhone) saved.SelectedItem = IPhoneItem;
        }
    }

    // ----- Thư mục và danh sách file -----

    void ChooseFolder()
    {
        using (var dialog = new FolderBrowserDialog
        {
            Description = L.T("Chọn nơi lưu file nhận được (bấm \"Make New Folder\" để tạo thư mục mới)"),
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
        catch (Exception e) { Say(L.T("Không mở được thư mục lưu: ") + e.Message); }
    }

    void ShowFiles()
    {
        List<FileSystemInfo> found;
        try
        {
            found = new DirectoryInfo(inbox).GetFileSystemInfos()
                .Where(f => f.Extension != ".part" && (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .OrderByDescending(f => f.CreationTimeUtc).Take(500).ToList();
        }
        catch (Exception) { found = new List<FileSystemInfo>(); }

        int load = ++listing;
        files.BeginUpdate();
        files.Items.Clear();
        thumbs.Images.Clear();
        thumbs.Images.Add(new Bitmap(thumbs.ImageSize.Width, thumbs.ImageSize.Height));
        foreach (var entry in found)
        {
            var file = entry as FileInfo;
            var item = new ListViewItem(entry.Name, 0) { Tag = entry.FullName };
            item.SubItems.Add(file == null ? L.T("Thư mục") : Readable(file.Length));
            item.SubItems.Add(entry.CreationTime.ToString("dd/MM/yyyy HH:mm"));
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
        if (files.SelectedItems.Count > 0) OpenFile((string)files.SelectedItems[0].Tag);
    }

    void OpenFile(string path)
    {
        // File do máy khác gửi tới: hỏi trước khi chạy chương trình
        var risky = new[] { ".exe", ".msi", ".bat", ".cmd", ".com", ".scr", ".ps1", ".vbs", ".js", ".hta", ".jar", ".reg", ".lnk" };
        if (File.Exists(path) && risky.Contains(Path.GetExtension(path).ToLowerInvariant())
            && MessageBox.Show(this, L.T("Đây là file chạy được. Chỉ mở nếu bạn chắc chắn nó an toàn.\n\nVẫn mở?"),
                "LanShare", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        try { Process.Start(path); }
        catch (Exception e) { Say(L.T("Không mở được: ") + e.Message); }
    }

    // ----- Cài đặt và tường lửa -----

    void RunSetup()
    {
        SaveConfig();
        UnregisterHotKey(Handle, HotkeyId); // để ô chọn phím bắt được cả tổ hợp đang dùng
        var installed = Setup.Show(this);
        RegisterShortcut();
        if (Setup.LanguageChanged && installed == null && Setup.Action == null)
        {
            // Mở lại để đổi chữ trên mọi màn hình
            Process.Start(Application.ExecutablePath, "--wait " + Process.GetCurrentProcess().Id);
            Quit();
            return;
        }
        if (Setup.Action == "update") { SendUpdate(); return; }
        if (Setup.Action == "uninstall")
        {
            if (Setup.Uninstall()) Quit();
            return;
        }
        if (installed != null)
        {
            Process.Start(installed, "--wait " + Process.GetCurrentProcess().Id);
            Quit();
            return;
        }
        Run(CheckFirewall);
    }

    void CheckFirewall()
    {
        bool allowed = Setup.FirewallAllowed(Application.ExecutablePath);
        Ui(() => firewall.Visible = !allowed);
    }

    // ----- Gửi -----

    static void Run(Action action) { new Thread(() => action()) { IsBackground = true }.Start(); }

    void Ui(Action action) { if (!IsDisposed) try { BeginInvoke(action); } catch (InvalidOperationException) { } }

    void Say(string text) { Ui(() => { log.Items.Add(DateTime.Now.ToString("HH:mm  ") + text); log.TopIndex = log.Items.Count - 1; }); }

    // Việc cần làm khi bấm vào thông báo đang hiện; null thì chỉ mở cửa sổ
    Action balloonClick;

    void Balloon(string title, string text, Action click = null)
    {
        Ui(() =>
        {
            if (Visible && Form.ActiveForm == this) return;
            balloonClick = click;
            notify.ShowBalloonTip(4000, title, text, ToolTipIcon.Info);
        });
    }

    // Đường link http/https đầu tiên trong đoạn văn bản, hoặc null
    static string FirstLink(string text)
    {
        var found = Regex.Match(text, "https?://[^\\s<>\"]+", RegexOptions.IgnoreCase);
        return found.Success ? found.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '\'') : null;
    }

    void SendPaths(string[] paths)
    {
        var items = Collect(paths);
        if (items == null) return;
        if (items.Count == 0) Say(L.T("Không có file nào để gửi (thư mục trống?)"));
        else Send(items, null);
    }

    // File và mọi file trong thư mục; null nếu không đọc được
    List<Outgoing> Collect(string[] paths)
    {
        var items = new List<Outgoing>();
        try
        {
            foreach (var path in paths)
            {
                if (File.Exists(path))
                    items.Add(new Outgoing { Path = path, Name = Path.GetFileName(path), Size = new FileInfo(path).Length,
                        Modified = File.GetLastWriteTimeUtc(path).Ticks });
                else if (Directory.Exists(path))
                {
                    var parent = Path.GetDirectoryName(path.TrimEnd('\\')) ?? path;
                    foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                        items.Add(new Outgoing
                        {
                            Path = file,
                            Name = file.Substring(parent.TrimEnd('\\').Length + 1).Replace('\\', '/'),
                            Size = new FileInfo(file).Length,
                            Modified = File.GetLastWriteTimeUtc(file).Ticks
                        });
                }
            }
        }
        catch (Exception e) { Say(L.T("Không đọc được: ") + e.Message); return null; }
        return items;
    }

    void RegisterShortcut()
    {
        int modifiers;
        Keys key;
        Setup.GetHotkey(out modifiers, out key);
        if (key != Keys.None && !RegisterHotKey(Handle, HotkeyId, modifiers | 0x4000, (int)key))
            Say(Setup.HotkeyText + L.T(" đang bị phần mềm khác dùng"));
    }

    // Tự thêm mục chuột phải trỏ tới bản đang chạy, trừ khi người dùng đã tắt
    void AddContextMenu()
    {
        try { if (Setup.ContextMenu) Setup.SetContextMenu(true, Application.ExecutablePath); }
        catch (Exception e) { Say(L.T("Menu chuột phải") + ": " + e.Message); }
    }

    // Explorer chạy app một lần cho mỗi file được chọn: gom lại thành một đợt gửi
    void Queue(IEnumerable<string> paths)
    {
        queued.AddRange(paths);
        gather.Stop();
        gather.Start();
    }

    // Phím tắt và menu ở khay: gửi ngay những gì đang có trong clipboard
    void SendClipboard()
    {
        try
        {
            if (Clipboard.ContainsFileDropList()) SendPaths(Clipboard.GetFileDropList().Cast<string>().ToArray());
            else if (Clipboard.ContainsText())
            {
                var bytes = Encoding.UTF8.GetBytes(Clipboard.GetText());
                if (bytes.Length > Proto.MaxText) Balloon(L.T("Không gửi được"), L.T("Văn bản quá dài (tối đa 1 MB)"));
                else Send(new List<Outgoing> { new Outgoing { Name = "", Text = bytes, Size = bytes.Length } }, null);
            }
            else if (Clipboard.ContainsImage())
            {
                var folder = Path.Combine(Path.GetTempPath(), "LanShare");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, "anh-dan-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
                using (var image = Clipboard.GetImage()) image.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                SendPaths(new[] { file });
            }
            else Balloon(L.T("Không có gì để gửi"), L.T("Clipboard đang trống"));
        }
        catch (Exception e) { Say(L.T("Không đọc được clipboard: ") + e.Message); }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmHotkey && message.WParam.ToInt32() == HotkeyId) SendClipboard();
        base.WndProc(ref message);
    }

    // Bản cập nhật cho điện thoại nằm sẵn trong exe
    void SendUpdate()
    {
        var file = Path.Combine(Path.GetTempPath(), "LanShare", "LanShare.apk");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        using (var resource = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("LanShare.apk"))
        {
            if (resource == null) { Say(L.T("Bản này không kèm APK")); return; }
            using (var output = File.Create(file)) resource.CopyTo(output);
        }
        SendPaths(new[] { file });
    }

    void ShowPairing()
    {
        var address = LocalAddresses().Select(a => a.Address.ToString()).FirstOrDefault();
        if (address == null) { Say(L.T("Máy chưa vào mạng")); return; }
        using (pairBox = new PairBox(Icon, address, () => pin)) pairBox.ShowDialog(this);
        pairBox = null;
    }

    void ShowBrowse()
    {
        var target = host.Text.Trim();
        var peer = saved.SelectedItem as Peer;
        if (target.Length == 0 || peer == null)
        {
            Say(L.T("Chọn điện thoại đã lưu trong danh sách trước"));
            return;
        }
        if (browse != null && !browse.IsDisposed) browse.Close();
        browse = new BrowseForm(Icon, target, book, inbox);
        browse.Show(this);
    }

    void DropOldParts()
    {
        try
        {
            foreach (var file in Directory.GetFiles(inbox, "~*.part", SearchOption.AllDirectories))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(7)) File.Delete(file);
        }
        catch (Exception) { } // không dọn được thì thôi
    }

    void OpenPasteBox()
    {
        if (pasteBox == null)
        {
            pasteBox = new PasteBox(Icon);
            pasteBox.Send += SendPasted;
        }
        var peer = saved.SelectedItem as Peer;
        var target = host.Text.Trim();
        pasteBox.Open(this, target.Length == 0 ? L.T("Chưa chọn máy nhận") : L.T("Gửi đến: ") + (peer != null ? peer.Name + " (" + target + ")" : target == IPhone ? IPhoneItem : target));
    }

    void SendPasted()
    {
        if (host.Text.Trim().Length == 0)
        {
            pasteBox.Warn(L.T("Chọn máy nhận ở cửa sổ chính trước"));
            return;
        }
        var items = Collect(pasteBox.Paths);
        if (items == null) return;
        if (pasteBox.Message.Length > 0)
        {
            var bytes = Encoding.UTF8.GetBytes(pasteBox.Message);
            if (bytes.Length > Proto.MaxText) { pasteBox.Warn(L.T("Văn bản quá dài (tối đa 1 MB)")); return; }
            items.Add(new Outgoing { Name = "", Text = bytes, Size = bytes.Length });
        }
        if (items.Count == 0)
        {
            pasteBox.Warn(L.T("Chưa có gì để gửi"));
            return;
        }
        pasteBox.Hide();
        // Gửi xong mới xoá, lỗi thì mở lại vẫn còn nội dung
        Send(items, () => pasteBox.Clear());
    }

    void Send(List<Outgoing> items, Action sent)
    {
        var target = host.Text.Trim();
        var typed = peerPin.Text.Replace(" ", "");
        int code = 0; // 0 = dùng khoá đã ghép đôi
        // Đích là IP của chính chiếc iPhone đang mở trang thì gửi lên trang, vì iPhone không có app để nhận
        if (web != null && (target.Length == 0 || target == web.LastAddress)
            && (DateTime.UtcNow - web.LastSeen).TotalMinutes < 10) target = IPhone;
        if (target.Length == 0 || (target != IPhone && typed.Length > 0 && !int.TryParse(typed, out code)))
        {
            ShowWindow();
            Say(L.T("Chọn thiết bị đã lưu, hoặc nhập IP và PIN của máy nhận"));
            return;
        }
        if (target == IPhone)
        {
            SaveConfig();
            SendToWeb(items, sent);
            return;
        }
        SaveConfig();
        var job = new Job { Total = items.Sum(i => i.Size) };
        Run(() =>
        {
            lock (sending) // gửi lần lượt từng đợt
            {
                Track(job, L.T("Gửi"));
                int done = 0;
                try
                {
                    var batch = new Batch { Count = items.Count, Total = job.Total };
                    foreach (var item in items)
                    {
                        SendOne(target, code, item, batch, job);
                        done++;
                        Ui(() => peerPin.Text = ""); // đã ghép đôi, không cần PIN nữa
                    }
                    Say(done > 1 ? L.T("Đã gửi ") + done + L.T(" mục") : items[0].Text != null ? L.T("Đã gửi văn bản") : L.T("Đã gửi ") + items[0].Name);
                    if (sent != null) Ui(sent);
                    Balloon(L.T("Đã gửi"), done > 1 ? done + L.T(" mục") : items[0].Text != null ? L.T("Văn bản") : items[0].Name);
                }
                catch (Exception e)
                {
                    Say(job.Cancelled ? L.T("Đã huỷ sau ") + done + "/" + items.Count + L.T(" mục") : L.T("Lỗi: ") + e.Message);
                    if (!job.Cancelled) Balloon(L.T("Gửi không thành công"), e.Message);
                    if (!job.Cancelled && web != null && e is SocketException)
                        Say(L.T("Nếu đang dùng iPhone, chọn \"iPhone (web)\" trong danh sách thiết bị"));
                }
                finally { Untrack(job); }
            }
        });
    }

    // Đứt mạng giữa chừng thì tự thử lại, máy nhận cho biết đã có bao nhiêu để gửi tiếp
    void SendOne(string target, int code, Outgoing item, Batch batch, Job job)
    {
        long before = job.Done;
        var key = item.Text != null ? null : Proto.TransferKey(item.Name, item.Size, item.Modified);
        for (int attempt = 1; ; attempt++)
        {
            job.Done = before;
            try
            {
                using (Stream data = item.Text != null ? (Stream)new MemoryStream(item.Text) : File.OpenRead(item.Path))
                    Proto.Send(target, Proto.TcpPort, code, item.Text != null ? Proto.Text : Proto.File, item.Name, data,
                        data.Length, key, batch, book, job);
                return;
            }
            catch (Rejected) { throw; }
            catch (Exception) { if (job.Cancelled || attempt == 4) throw; }
            Say(L.T("Mất kết nối, thử lại lần ") + attempt + "...");
            for (int i = 0; i < attempt * 20 && !job.Cancelled; i++) Thread.Sleep(100);
            if (job.Cancelled) throw new IOException(L.T("Đã huỷ"));
        }
    }

    // Hỏi người dùng một lần cho cả đợt gửi
    bool Approve(Received info)
    {
        if (!Setup.AskFirst) return true;
        lock (asking)
        {
            bool answer;
            if (approved.TryGetValue(info.BatchId, out answer)) return answer;
            var what = info.Kind == Proto.Text ? L.T("một đoạn văn bản")
                : info.Count > 1 ? info.Count + " file (" + Readable(info.Total) + ")" : info.Name + " (" + Readable(info.Size) + ")";
            answer = (bool)Invoke((Func<bool>)(() => ApproveBox.Ask(Icon, info.Sender + L.T(" muốn gửi ") + what + ".")));
            approved[info.BatchId] = answer;
            return answer;
        }
    }

    // "45% · 12 MB/s · còn 0:20"
    internal static string Pace(Job job, long total, double seconds, out int percent)
    {
        total = Math.Max(total, 1);
        long done = Math.Min(job.Done, total);
        double speed = job.Moved / Math.Max(seconds, 0.001);
        var left = TimeSpan.FromSeconds(Math.Ceiling((total - done) / Math.Max(speed, 1)));
        percent = (int)(done * 100 / total);
        return percent + "% · " + Readable((long)speed) + L.T("/s · còn ") + left.ToString(left.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
    }

    // Hiện tiến độ, tốc độ, thời gian còn lại; cho phép huỷ
    void Track(Job job, string verb)
    {
        var watch = Stopwatch.StartNew();
        long shown = -1000;
        job.Progress = () =>
        {
            if (watch.ElapsedMilliseconds - shown < 300 && job.Done < job.Total) return;
            shown = watch.ElapsedMilliseconds;
            int percent;
            var text = verb + " " + Pace(job, job.Total, watch.Elapsed.TotalSeconds, out percent);
            Ui(() => { bar.Value = percent; status.Text = text; });
        };
        lock (jobs) jobs.Add(job);
        Ui(() => { bar.Value = 0; bar.Visible = cancel.Visible = true; status.Text = verb + "..."; });
    }

    void Untrack(Job job)
    {
        bool idle;
        lock (jobs) { jobs.Remove(job); idle = jobs.Count == 0; }
        if (idle) Ui(() => { bar.Visible = cancel.Visible = false; status.Text = L.T("Kéo thả file hoặc thư mục vào đây"); });
    }

    // ----- iPhone (trang web) -----

    void ShowWeb()
    {
        if (webBox != null && !webBox.IsDisposed)
        {
            webBox.WindowState = FormWindowState.Normal;
            webBox.Activate();
            return;
        }
        if (!EnsureWeb()) return;
        var address = LocalAddresses().Select(a => a.Address.ToString()).FirstOrDefault();
        webBox = new WebBox(Icon, address, web, File.Exists(WebFlag), token =>
        {
            Directory.CreateDirectory(Data);
            if (token == null) File.Delete(WebFlag);
            else File.WriteAllText(WebFlag, token);
        });
        webBox.FormClosed += delegate { if (!File.Exists(WebFlag)) StopWeb(); };
        webBox.Show();
    }

    bool EnsureWeb()
    {
        if (web != null) return true;
        var share = new WebShare(File.Exists(WebFlag) ? File.ReadAllText(WebFlag).Trim() : null)
        {
            Folder = () => inbox,
            Approve = Approve,
            Arrived = Deliver,
            Begin = () =>
            {
                var job = new Job();
                Track(job, L.T("Nhận"));
                return job;
            },
            End = Untrack,
            Failed = message => Say(L.T("Lỗi: ") + message),
            Connected = address => Ui(PickIPhone)
        };
        try { share.Start(WebShare.DefaultPort); }
        catch (SocketException e)
        {
            Say(L.T("Không mở được trang web cho iPhone: ") + e.Message);
            return false;
        }
        web = share;
        webPicked = false;
        ShowPeers();
        return true;
    }

    void StopWeb()
    {
        if (web == null) return;
        web.Dispose();
        web = null;
        if (host.Text.Trim() == IPhone) host.Text = beforeIPhone;
        ShowPeers();
    }

    // iPhone vừa mở trang: chọn luôn làm đích để kéo thả, phím tắt gửi được ngay
    void PickIPhone()
    {
        if (web == null || webPicked || host.Text.Trim() == IPhone) return;
        webPicked = true;
        beforeIPhone = host.Text.Trim();
        host.Text = IPhone;
        peerPin.Text = "";
        ShowPeers();
        Say(L.T("Đã chọn iPhone (web) làm đích gửi"));
    }

    static readonly string WebCopies = Path.Combine(Path.GetTempPath(), "LanShare", "web");

    // Gửi tới iPhone = đưa lên trang web để iPhone tải về
    void SendToWeb(List<Outgoing> items, Action sent)
    {
        if (web == null) ShowWeb();
        if (web == null) return;
        try
        {
            foreach (var item in items)
            {
                if (item.Text != null) { web.Note = Encoding.UTF8.GetString(item.Text); continue; }
                var path = item.Path;
                // Ảnh chụp màn hình dán vào nằm ở thư mục tạm và bị xoá sau khi gửi: chép sang chỗ riêng
                if (path.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
                {
                    var folder = Path.Combine(WebCopies, Peers.Hex(Peers.Random(6)));
                    Directory.CreateDirectory(folder);
                    var copy = Path.Combine(folder, Path.GetFileName(path));
                    File.Copy(path, copy);
                    path = copy;
                }
                web.Share(path);
            }
        }
        catch (IOException e) { Say(L.T("Lỗi: ") + e.Message); return; }
        if (webBox != null && !webBox.IsDisposed) webBox.Reload();
        Say(L.T("Đã đưa sang trang iPhone: ") + items.Count + L.T(" mục"));
        if ((DateTime.UtcNow - web.LastSeen).TotalSeconds > 8) Say(L.T("iPhone chưa mở trang, mở trang trên iPhone để tải"));
        if (sent != null) sent();
    }

    // File gửi từ Phím tắt đến lẻ từng cái: chờ yên 4 giây rồi báo một lần
    void CountLoose(string path)
    {
        lock (batches)
        {
            looseFiles++;
            loosePath = path;
            if (looseTimer == null) looseTimer = new System.Threading.Timer(state =>
            {
                int count;
                string last;
                lock (batches) { count = looseFiles; last = loosePath; looseFiles = 0; }
                if (count == 1) Balloon(L.T("Đã nhận từ ") + IPhone, Path.GetFileName(last) + "\n" + L.T("Bấm để mở"), () => OpenFile(last));
                else if (count > 1) Balloon(L.T("Đã nhận từ ") + IPhone, count + L.T(" file") + "\n" + L.T("Bấm để mở"),
                    () => Process.Start("explorer.exe", "/select,\"" + last + "\""));
            });
            looseTimer.Change(4000, Timeout.Infinite);
        }
    }

    // ----- Nhận -----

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
                    var job = new Job();
                    Track(job, L.T("Nhận"));
                    try { Deliver(Proto.Receive(client, pin, inbox, book, job, Approve)); }
                    catch (Exception e) { Say(job.Cancelled ? L.T("Đã huỷ nhận") : L.T("Lỗi: ") + e.Message); }
                    finally
                    {
                        Untrack(job);
                        lastReceive = DateTime.UtcNow;
                        Interlocked.Decrement(ref receiving);
                    }
                });
            }
        }
        catch (Exception e) { Say(L.T("Không nhận file được: ") + e.Message); }
    }

    // Một đợt gửi nhiều file chỉ báo một lần
    class BatchNotice
    {
        public int Done, Count;
        public string Sender, Path;
        public System.Threading.Timer Timer;
    }

    const int BatchWait = 15000; // không có file mới sau từng này thì coi như đợt gửi đã dừng
    readonly Dictionary<string, BatchNotice> batches = new Dictionary<string, BatchNotice>();

    void CountInBatch(Received got)
    {
        lock (batches)
        {
            BatchNotice batch;
            if (!batches.TryGetValue(got.BatchId, out batch))
            {
                batch = batches[got.BatchId] = new BatchNotice { Count = got.Count, Sender = got.Sender };
                batch.Timer = new System.Threading.Timer(state => ShowBatch((BatchNotice)state), batch, Timeout.Infinite, Timeout.Infinite);
            }
            batch.Done = Math.Min(batch.Done + 1, batch.Count);
            if (got.Path != null) batch.Path = got.Path;
            batch.Timer.Change(batch.Done == batch.Count ? 0 : BatchWait, Timeout.Infinite);
        }
    }

    void ShowBatch(BatchNotice batch)
    {
        bool busy;
        lock (jobs) busy = jobs.Count > 0;
        string files, path;
        lock (batches)
        {
            if (batch.Done < batch.Count && busy)
            {
                batch.Timer.Change(BatchWait, Timeout.Infinite);
                return;
            }
            files = (batch.Done < batch.Count ? batch.Done + "/" + batch.Count : batch.Count.ToString()) + L.T(" file");
            path = batch.Path;
        }
        if (path == null) return;
        Balloon(L.T("Đã nhận từ ") + batch.Sender, files + "\n" + L.T("Bấm để mở"),
            () => Process.Start("explorer.exe", "/select,\"" + path + "\""));
    }

    void Deliver(Received got)
    {
        if (got.Kind == Proto.Pair)
        {
            Say(L.T("Đã ghép đôi với ") + got.Sender);
            Balloon(L.T("Đã ghép đôi"), got.Sender);
            Ui(() =>
            {
                if (pairBox != null) pairBox.Close();
                var peer = book.All().LastOrDefault(x => x.Name == got.Sender);
                if (peer != null) host.Text = peer.Ip;
                ShowPeers();
                SaveConfig();
            });
            return;
        }
        if (got.Text == null)
        {
            var name = Path.GetFileName(got.Path);
            Say(L.T("Đã nhận ") + name);
            var path = got.Path;
            if (got.Count == 0) CountLoose(path);
            else if (got.Count > 1) CountInBatch(got);
            else Balloon(L.T("Đã nhận từ ") + got.Sender, name + "\n" + L.T("Bấm để mở"), () => OpenFile(path));
            return;
        }
        Ui(() =>
        {
            try
            {
                if (got.Text.Length > 0) Clipboard.SetText(got.Text);
                Say(L.T("Văn bản từ ") + got.Sender + L.T(" đã vào clipboard"));
            }
            catch (Exception e) { Say(L.T("Không chép được vào clipboard: ") + e.Message); }
        });
        if (got.Count > 1) CountInBatch(got); // đoạn chữ gửi kèm file cũng tính vào đợt
        var preview = got.Text.Length > 120 ? got.Text.Substring(0, 120) + "..." : got.Text;
        var link = FirstLink(got.Text);
        Action open = null;
        if (link != null)
        {
            preview += "\n" + L.T("Bấm để mở liên kết");
            open = () =>
            {
                try { Process.Start(link); }
                catch (Exception e) { Say(L.T("Không mở được: ") + e.Message); }
            };
        }
        Balloon(L.T("Văn bản từ ") + got.Sender + L.T(" (đã chép)"), preview, open);
    }

    // ----- Tìm máy -----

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
        catch (SocketException e) { Say(L.T("Máy khác sẽ không tự tìm thấy máy này: ") + e.Message); }
    }

    // Windows báo lỗi ở Receive khi một máy từ chối gói UDP đã gửi; tắt đi để không đứt vòng lặp
    static void IgnoreReset(UdpClient udp) { udp.Client.IOControl(-1744830452, new byte[] { 0 }, null); }

    void Discover()
    {
        Say(L.T("Đang tìm..."));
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
                            var address = from.Address.ToString();
                            var id = text.Substring(9, 32);
                            found[address] = text.Substring(41);
                            book.Seen(id, text.Substring(41), address); // máy đã lưu đổi IP thì cập nhật
                            if (book.Key(id) != null) preferred = address;
                        }
                    }
                }
            }
            catch (SocketException) { } // hết thời gian chờ
        }
        foreach (var device in found) Say(L.T("Thấy ") + device.Value + " (" + device.Key + ")");
        if (found.Count == 0) Say(L.T("Không thấy máy nào. Hãy mở app bên kia."));
        else Ui(() => { host.Text = preferred ?? found.Keys.First(); ShowPeers(); SaveConfig(); });
    }
}
