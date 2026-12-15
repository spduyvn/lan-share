using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

// Cửa sổ cho iPhone: mã QR mở trang web, danh sách file và chữ muốn đưa sang.
class WebBox : Form
{
    class Entry
    {
        public int Id;
        public string Path;
        public override string ToString() { return System.IO.Path.GetFileName(Path); }
    }

    readonly ListBox list = new ListBox();
    readonly TextBox note = new TextBox();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
    readonly WebShare web;

    // Đọc lại danh sách và chữ (cửa sổ chính có thể vừa đưa thêm sang)
    public void Reload()
    {
        list.Items.Clear();
        foreach (var item in web.Shared()) list.Items.Add(new Entry { Id = item.Key, Path = item.Value });
        if (note.Text != web.Note) note.Text = web.Note;
    }

    // keep: có đang "luôn bật" không; save: lưu hoặc bỏ mã (null = tắt luôn bật)
    public WebBox(Icon icon, string address, WebShare web, bool keep, Action<string> save)
    {
        this.web = web;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "iPhone (Safari)";
        Tag = "card";
        Font = new Font("Segoe UI", 9.5f);
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(380, 632);

        var picture = new PictureBox { SizeMode = PictureBoxSizeMode.CenterImage, BackColor = Color.White };
        picture.SetBounds(90, 12, 200, 200);
        var help = new Label { Text = L.T("Quét bằng camera iPhone, cùng mạng với laptop"), TextAlign = ContentAlignment.MiddleCenter };
        help.SetBounds(12, 216, 356, 36);
        var always = new CheckBox { Text = L.T("Giữ bật cả khi đóng cửa sổ"), Checked = keep };
        always.SetBounds(16, 254, 348, 24);
        var renew = new Button { Text = L.T("Đổi mã"), FlatStyle = FlatStyle.Flat };
        renew.SetBounds(16, 282, 170, 30);
        var copy = new Button { Text = L.T("Chép địa chỉ"), FlatStyle = FlatStyle.Flat };
        copy.SetBounds(194, 282, 170, 30);

        var filesLabel = new Label { Text = L.T("File cho iPhone tải (kéo thả vào đây)"), Tag = "sub" };
        filesLabel.SetBounds(16, 322, 348, 20);
        list.SetBounds(16, 344, 348, 78);
        list.IntegralHeight = false;
        list.SelectionMode = SelectionMode.MultiExtended;
        list.BorderStyle = BorderStyle.FixedSingle;
        var add = new Button { Text = L.T("Thêm file"), FlatStyle = FlatStyle.Flat };
        add.SetBounds(16, 428, 170, 30);
        var remove = new Button { Text = L.T("Bỏ"), FlatStyle = FlatStyle.Flat };
        remove.SetBounds(194, 428, 170, 30);

        var noteLabel = new Label { Text = L.T("Chữ cho iPhone"), Tag = "sub" };
        noteLabel.SetBounds(16, 466, 348, 20);
        note.Multiline = true;
        note.ScrollBars = ScrollBars.Vertical;
        note.BorderStyle = BorderStyle.FixedSingle;
        note.SetBounds(16, 488, 348, 66);
        var warning = new Label
        {
            Tag = "sub",
            TextAlign = ContentAlignment.MiddleCenter
        };
        warning.SetBounds(12, 564, 356, 56);
        Controls.AddRange(new Control[] { picture, help, always, renew, copy, filesLabel, list, add, remove, noteLabel, note, warning });
        ResumeLayout(false);
        PerformLayout();

        Func<string> url = () => "http://" + address + ":" + WebShare.DefaultPort + "/" + web.Token + "/";
        Action draw = () =>
        {
            warning.Text = always.Checked
                ? L.T("Luôn bật: ai lấy được địa chỉ này đều gửi và tải được. Kết nối không mã hoá, chỉ dùng ở mạng tin cậy.")
                : L.T("Đóng cửa sổ là ngắt. Kết nối này không mã hoá, chỉ dùng ở mạng tin cậy.");
            if (address != null) picture.Image = Qr.Draw(url(), picture.Width);
        };
        Action<string[]> share = paths =>
        {
            foreach (var path in paths)
                if (File.Exists(path)) web.Share(path);
            Reload();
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
            if (address == null) return;
            try { Clipboard.SetText(url()); }
            catch (System.Runtime.InteropServices.ExternalException) { } // clipboard đang bị app khác giữ
        };
        // Cho biết iPhone có đang mở trang không
        var scan = help.Text;
        timer.Tick += delegate
        {
            help.Text = (DateTime.UtcNow - web.LastSeen).TotalSeconds < 8 ? L.T("iPhone đang mở trang") : scan;
        };
        add.Click += delegate
        {
            using (var dialog = new OpenFileDialog { Multiselect = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) share(dialog.FileNames);
        };
        remove.Click += delegate
        {
            foreach (var entry in new List<object>(System.Linq.Enumerable.Cast<object>(list.SelectedItems)))
            {
                web.Unshare(((Entry)entry).Id);
                list.Items.Remove(entry);
            }
        };
        note.TextChanged += delegate { web.Note = note.Text; };
        AllowDrop = true;
        DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        DragDrop += (s, e) => share((string[])e.Data.GetData(DataFormats.FileDrop));

        Load += delegate
        {
            Theme.Apply(this);
            Reload();
            draw();
            if (address == null) help.Text = scan = L.T("Máy chưa vào mạng");
            timer.Start();
        };
        FormClosed += delegate { timer.Stop(); };
    }
}
