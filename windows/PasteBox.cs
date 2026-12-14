using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

// Cửa sổ để dán (hoặc kéo thả) văn bản, file, thư mục, ảnh chụp màn hình rồi gửi một lượt
class PasteBox : Form
{
    readonly TextBox text = new TextBox();
    readonly ListBox list = new ListBox();
    readonly Label target = new Label(), note = new Label();
    readonly Button send;
    // Ảnh dán từ clipboard được lưu tạm ở đây
    static readonly string Temp = Path.Combine(Path.GetTempPath(), "LanShare");

    public event Action Send;

    public PasteBox(Icon icon)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = L.T("Dán để gửi");
        Tag = "card";
        Font = new Font("Segoe UI", 9.5f);
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(480, 436);

        Put(new Label { Text = L.T("Bấm Ctrl+V để dán chữ, file, thư mục hoặc ảnh chụp màn hình"), Tag = "accent" }, 16, 14, 448, 20);
        text.Multiline = true;
        text.ScrollBars = ScrollBars.Vertical;
        text.MaxLength = int.MaxValue;
        text.BorderStyle = BorderStyle.FixedSingle;
        Put(text, 16, 40, 448, 170);
        Put(new Label { Text = L.T("File đính kèm (chọn rồi bấm Delete để bỏ)"), Tag = "sub" }, 16, 222, 448, 20);
        list.SelectionMode = SelectionMode.MultiExtended;
        list.HorizontalScrollbar = false;
        list.IntegralHeight = false;
        list.BorderStyle = BorderStyle.FixedSingle;
        // Chỉ hiện tên; mục vẫn giữ đường dẫn đầy đủ
        list.FormattingEnabled = true;
        list.Format += (s, e) =>
        {
            var path = (string)e.ListItem;
            e.Value = Path.GetFileName(path.TrimEnd('\\')) + (Directory.Exists(path) ? L.T("  (thư mục)") : "");
        };
        Put(list, 16, 244, 448, 100);
        note.Tag = "sub";
        Put(note, 16, 352, 448, 20);
        target.Tag = "sub";
        target.AutoEllipsis = true;
        Put(target, 16, 372, 448, 20);

        var paste = Flat(L.T("Dán"), false);
        var clear = Flat(L.T("Xoá hết"), false);
        send = Flat(L.T("Gửi"), true);
        Put(paste, 16, 398, 90, 30);
        Put(clear, 112, 398, 90, 30);
        Put(send, 330, 398, 134, 30);
        ResumeLayout(false);

        paste.Click += delegate { PasteClipboard(); };
        clear.Click += delegate { Clear(); };
        send.Click += delegate { if (Send != null) Send(); };
        list.KeyDown += (s, e) =>
        {
            if (e.KeyCode != Keys.Delete) return;
            foreach (var index in list.SelectedIndices.Cast<int>().OrderByDescending(i => i).ToList()) list.Items.RemoveAt(index);
        };
        DropTarget(this);
        // Đóng chỉ ẩn đi: nội dung còn nguyên để mở lại, ví dụ khi gửi lỗi
        FormClosing += (s, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            Hide();
        };
    }

    public string Message { get { return text.Text; } }

    public string[] Paths { get { return list.Items.Cast<string>().ToArray(); } }

    public void Open(IWin32Window owner, string destination)
    {
        target.Text = destination;
        note.Text = "";
        Theme.Apply(this);
        if (!Visible) Show(owner);
        Activate();
        text.Focus();
    }

    public void Warn(string message) { note.Text = message; }

    public void Clear()
    {
        foreach (var path in Paths.Where(p => p.StartsWith(Temp, StringComparison.OrdinalIgnoreCase)))
            try { File.Delete(path); }
            catch (IOException) { }
        list.Items.Clear();
        text.Clear();
        note.Text = "";
    }

    void PasteClipboard()
    {
        try
        {
            if (!Accept(Clipboard.GetDataObject())) Warn(L.T("Clipboard đang trống hoặc không phải chữ, file, ảnh"));
        }
        catch (Exception e) { Warn(L.T("Không đọc được clipboard: ") + e.Message); }
    }

    // Dùng chung cho dán và kéo thả
    public bool Accept(IDataObject data)
    {
        if (data == null) return false;
        note.Text = "";
        var files = data.GetData(DataFormats.FileDrop) as string[];
        if (files != null)
        {
            foreach (var path in files.Where(p => (File.Exists(p) || Directory.Exists(p)) && !list.Items.Contains(p)))
                list.Items.Add(path);
            return true;
        }
        var words = data.GetData(DataFormats.UnicodeText) as string;
        if (!string.IsNullOrEmpty(words))
        {
            text.SelectedText = words.Replace("\r\n", "\n").Replace("\n", "\r\n");
            return true;
        }
        var image = data.GetData(DataFormats.Bitmap) as Image;
        if (image == null) return false;
        Directory.CreateDirectory(Temp);
        var name = Path.Combine(Temp, "anh-dan-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
        image.Save(name, ImageFormat.Png);
        list.Items.Add(name);
        return true;
    }

    protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg, Keys keys)
    {
        if (keys == (Keys.Control | Keys.V) || keys == (Keys.Shift | Keys.Insert)) { PasteClipboard(); return true; }
        if (keys == (Keys.Control | Keys.Enter)) { if (Send != null) Send(); return true; }
        if (keys == Keys.Escape) { Hide(); return true; }
        return base.ProcessCmdKey(ref msg, keys);
    }

    void DropTarget(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter += (s, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText))
                e.Effect = DragDropEffects.Copy;
        };
        control.DragDrop += (s, e) => Accept(e.Data);
        foreach (Control child in control.Controls) DropTarget(child);
    }

    void Put(Control control, int x, int y, int width, int height)
    {
        control.SetBounds(x, y, width, height);
        Controls.Add(control);
    }

    static Button Flat(string label, bool filled)
    {
        var button = new Button { Text = label, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, UseMnemonic = false };
        button.FlatAppearance.BorderSize = 0;
        if (filled) button.Tag = "fill";
        return button;
    }
}
