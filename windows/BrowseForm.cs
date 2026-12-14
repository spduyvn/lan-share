using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

// Xem ảnh, video trên điện thoại và tải về. Điện thoại phải bật "Cho laptop duyệt ảnh".
class BrowseForm : Form
{
    class Item
    {
        public string Id, Name;
        public bool Video;
        public long Size;
        public DateTime Date;
    }

    const int Limit = 1000;
    readonly string host, inbox;
    readonly Peers book;
    readonly ListView view = new ListView();
    readonly ImageList thumbs = new ImageList();
    readonly Label status = new Label();
    readonly Button download, reload, cancel;
    readonly ProgressBar bar = new ProgressBar();
    Job listing = new Job(), transfer;

    public BrowseForm(Icon icon, string host, Peers book, string inbox)
    {
        this.host = host;
        this.book = book;
        this.inbox = inbox;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = L.T("Ảnh và video trên điện thoại");
        Font = new Font("Segoe UI", 9.5f);
        Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(820, 560);

        var top = new Panel { Dock = DockStyle.Top, Size = new Size(820, 48) };
        download = new Button { Text = L.T("Tải về"), Tag = "fill", FlatStyle = FlatStyle.Flat, Enabled = false };
        download.SetBounds(12, 9, 110, 30);
        reload = new Button { Text = L.T("Tải lại"), FlatStyle = FlatStyle.Flat };
        reload.SetBounds(130, 9, 90, 30);
        cancel = new Button { Text = L.T("Huỷ"), FlatStyle = FlatStyle.Flat, Visible = false };
        cancel.SetBounds(718, 9, 90, 30);
        cancel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        bar.SetBounds(0, 45, 820, 3);
        bar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        bar.Visible = false;
        status.Tag = "sub";
        status.AutoEllipsis = true;
        status.SetBounds(232, 15, 478, 20);
        status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        top.Controls.AddRange(new Control[] { download, reload, status, cancel, bar });
        view.Dock = DockStyle.Fill;
        view.BorderStyle = BorderStyle.None;
        view.LargeImageList = thumbs;
        Controls.Add(view);
        Controls.Add(top);
        ResumeLayout(false);
        PerformLayout();

        float scale;
        using (var g = CreateGraphics()) scale = g.DpiX / 96f;
        thumbs.ColorDepth = ColorDepth.Depth32Bit;
        thumbs.ImageSize = new Size((int)(120 * scale), (int)(120 * scale));

        view.SelectedIndexChanged += delegate { download.Enabled = view.SelectedItems.Count > 0 && transfer == null; };
        view.ItemActivate += delegate { Download(); };
        view.KeyDown += (s, e) =>
        {
            if (e.Control && e.KeyCode == Keys.A) foreach (ListViewItem item in view.Items) item.Selected = true;
        };
        download.Click += delegate { Download(); };
        reload.Click += delegate { Reload(); };
        cancel.Click += delegate { if (transfer != null) transfer.Cancel(); };
        Load += delegate { Theme.Apply(this); Reload(); };
        FormClosed += delegate
        {
            listing.Cancel();
            if (transfer != null) transfer.Cancel();
        };
    }

    void Ui(Action action) { if (!IsDisposed) try { BeginInvoke(action); } catch (InvalidOperationException) { } }

    void Say(string text) { Ui(() => status.Text = text); }

    static string Explain(Exception e)
    {
        return e.Message.Contains(L.T("chưa cho phép"))
            ? L.T("Điện thoại chưa cho phép: mở LanShare trên điện thoại > Cài đặt > bật \"Cho laptop duyệt ảnh\"")
            : L.T("Lỗi: ") + e.Message;
    }

    void Reload()
    {
        listing.Cancel();
        var job = listing = new Job();
        view.Items.Clear();
        thumbs.Images.Clear();
        var blank = new Bitmap(thumbs.ImageSize.Width, thumbs.ImageSize.Height);
        using (var g = Graphics.FromImage(blank)) g.Clear(Theme.Soft);
        thumbs.Images.Add(blank);
        status.Text = L.T("Đang lấy danh sách...");
        new Thread(() =>
        {
            try
            {
                using (var session = new Proto.BrowseSession(host, Proto.TcpPort, book, job))
                {
                    var data = new MemoryStream();
                    session.Request('L', "", data, null);
                    var items = System.Text.Encoding.UTF8.GetString(data.ToArray())
                        .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(Limit).Select(Parse).ToList();
                    Ui(() => Fill(items, job));
                    for (int i = 0; i < items.Count && !job.Cancelled; i++)
                    {
                        var picture = new MemoryStream();
                        try { session.Request('T', items[i].Id, picture, null); }
                        catch (Rejected) { continue; } // file hỏng hoặc vừa bị xoá
                        var image = Square(picture, thumbs.ImageSize, items[i].Video);
                        int index = i;
                        Ui(() =>
                        {
                            if (job != listing || image == null) return;
                            thumbs.Images.Add(image);
                            view.Items[index].ImageIndex = thumbs.Images.Count - 1;
                        });
                    }
                }
            }
            catch (Exception e) { if (!job.Cancelled) Say(Explain(e)); }
        }) { IsBackground = true }.Start();
    }

    static Item Parse(string line)
    {
        var part = line.Split(new[] { '\t' }, 5);
        return new Item
        {
            Id = part[0],
            Video = part[1] == "1",
            Size = long.Parse(part[2]),
            Date = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(long.Parse(part[3])).ToLocalTime(),
            Name = part[4]
        };
    }

    void Fill(List<Item> items, Job job)
    {
        if (job != listing) return;
        view.BeginUpdate();
        foreach (var item in items)
            view.Items.Add(new ListViewItem((item.Video ? "▶ " : "") + item.Date.ToString("dd/MM HH:mm"), 0)
            {
                Tag = item,
                ToolTipText = item.Name + " · " + Readable(item.Size)
            });
        view.ShowItemToolTips = true;
        view.EndUpdate();
        status.Text = items.Count + L.T(" mục mới nhất · Ctrl+A chọn hết, bấm đúp để tải");
    }

    static string Readable(long bytes) { return bytes < 1048576 ? (bytes / 1024) + " KB" : (bytes / 1048576.0).ToString("0.#") + " MB"; }

    static Bitmap Square(MemoryStream jpeg, Size size, bool video)
    {
        try
        {
            jpeg.Position = 0;
            using (var source = Image.FromStream(jpeg))
            {
                var canvas = new Bitmap(size.Width, size.Height);
                using (var g = Graphics.FromImage(canvas))
                {
                    // Cắt giữa cho vuông
                    int side = Math.Min(source.Width, source.Height);
                    g.DrawImage(source, new Rectangle(0, 0, size.Width, size.Height),
                        new Rectangle((source.Width - side) / 2, (source.Height - side) / 2, side, side), GraphicsUnit.Pixel);
                }
                return canvas;
            }
        }
        catch (ArgumentException) { return null; }
    }

    void Download()
    {
        if (transfer != null || view.SelectedItems.Count == 0) return;
        var items = view.SelectedItems.Cast<ListViewItem>().Select(i => (Item)i.Tag).ToList();
        var job = transfer = new Job();
        download.Enabled = false;
        bar.Value = 0;
        bar.Visible = cancel.Visible = true;
        long all = items.Sum(i => i.Size), shown = -1000;
        var watch = Stopwatch.StartNew();
        string current = "";
        job.Progress = () =>
        {
            if (watch.ElapsedMilliseconds - shown < 300) return;
            shown = watch.ElapsedMilliseconds;
            int percent;
            var text = LanShare.Pace(job, all, watch.Elapsed.TotalSeconds, out percent) + " · " + current;
            Ui(() => { bar.Value = percent; status.Text = text; });
        };
        new Thread(() =>
        {
            int done = 0;
            try
            {
                Directory.CreateDirectory(inbox);
                using (var session = new Proto.BrowseSession(host, Proto.TcpPort, book, job))
                    foreach (var item in items)
                    {
                        current = (done + 1) + "/" + items.Count + ": " + item.Name;
                        Say(L.T("Đang tải ") + current);
                        var part = Path.Combine(inbox, Guid.NewGuid().ToString("N").Substring(0, 8) + ".part");
                        try
                        {
                            string name;
                            using (var file = File.Create(part)) name = session.Request('G', item.Id, file, job);
                            var safe = Proto.SafeName(name);
                            var target = Path.Combine(inbox, safe);
                            for (int i = 1; File.Exists(target); i++)
                                target = Path.Combine(inbox, Path.GetFileNameWithoutExtension(safe) + " (" + i + ")" + Path.GetExtension(safe));
                            File.Move(part, target);
                        }
                        finally { if (File.Exists(part)) File.Delete(part); }
                        done++;
                    }
                Say(L.T("Đã tải ") + done + L.T(" file vào ") + inbox);
            }
            catch (Exception e)
            {
                Say(job.Cancelled ? L.T("Đã huỷ sau ") + done + "/" + items.Count + L.T(" mục")
                    : L.T("Tải được ") + done + "/" + items.Count + ". " + Explain(e));
            }
            finally
            {
                Ui(() =>
                {
                    transfer = null;
                    bar.Visible = cancel.Visible = false;
                    download.Enabled = view.SelectedItems.Count > 0;
                });
            }
        }) { IsBackground = true }.Start();
    }
}
