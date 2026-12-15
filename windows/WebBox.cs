using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Windows.Forms;

// Cửa sổ cho iPhone: mã QR mở trang web, danh sách file và chữ muốn đưa sang. Đóng cửa sổ là tắt trang.
class WebBox : Form
{
    class Entry
    {
        public int Id;
        public string Path;
        public override string ToString() { return System.IO.Path.GetFileName(Path); }
    }

    readonly ListBox list = new ListBox();

    public WebBox(Icon icon, string address, WebShare web)
    {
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
        picture.SetBounds(70, 12, 240, 240);
        var help = new Label { Text = L.T("Quét bằng camera iPhone, cùng mạng với laptop"), TextAlign = ContentAlignment.MiddleCenter };
        help.SetBounds(12, 258, 356, 38);

        var filesLabel = new Label { Text = L.T("File cho iPhone tải (kéo thả vào đây)"), Tag = "sub" };
        filesLabel.SetBounds(16, 302, 348, 20);
        list.SetBounds(16, 324, 348, 90);
        list.IntegralHeight = false;
        list.SelectionMode = SelectionMode.MultiExtended;
        list.BorderStyle = BorderStyle.FixedSingle;
        var add = new Button { Text = L.T("Thêm file"), FlatStyle = FlatStyle.Flat };
        add.SetBounds(16, 420, 170, 30);
        var remove = new Button { Text = L.T("Bỏ"), FlatStyle = FlatStyle.Flat };
        remove.SetBounds(194, 420, 170, 30);

        var noteLabel = new Label { Text = L.T("Chữ cho iPhone"), Tag = "sub" };
        noteLabel.SetBounds(16, 460, 348, 20);
        var note = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle };
        note.SetBounds(16, 482, 348, 70);
        var warning = new Label
        {
            Text = L.T("Đóng cửa sổ là ngắt. Kết nối này không mã hoá, chỉ dùng ở mạng tin cậy."),
            Tag = "sub",
            TextAlign = ContentAlignment.MiddleCenter
        };
        warning.SetBounds(12, 564, 356, 56);
        Controls.AddRange(new Control[] { picture, help, filesLabel, list, add, remove, noteLabel, note, warning });
        ResumeLayout(false);
        PerformLayout();

        Action<string[]> share = paths =>
        {
            foreach (var path in paths)
            {
                if (!File.Exists(path)) continue;
                int id = web.Share(path);
                bool known = false;
                foreach (Entry entry in list.Items) known |= entry.Id == id;
                if (!known) list.Items.Add(new Entry { Id = id, Path = path });
            }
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
            try
            {
                if (address == null) throw new IOException(L.T("Máy chưa vào mạng"));
                web.Start(WebShare.DefaultPort);
                picture.Image = Qr.Draw("http://" + address + ":" + WebShare.DefaultPort + "/" + web.Token + "/", picture.Width);
            }
            catch (IOException e) { help.Text = L.T("Không mở được trang web cho iPhone: ") + e.Message; }
            catch (SocketException e) { help.Text = L.T("Không mở được trang web cho iPhone: ") + e.Message; }
        };
        FormClosed += delegate { web.Dispose(); };
    }
}
