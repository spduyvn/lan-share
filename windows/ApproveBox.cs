using System;
using System.Drawing;
using System.Windows.Forms;

// Hỏi trước khi nhận. Không trả lời trong 60 giây coi như từ chối.
static class ApproveBox
{
    public static bool Ask(Icon icon, string question)
    {
        using (var form = new Form())
        {
            form.SuspendLayout();
            form.AutoScaleDimensions = new SizeF(96, 96);
            form.AutoScaleMode = AutoScaleMode.Dpi;
            form.Text = "LanShare";
            form.Tag = "card";
            form.Font = new Font("Segoe UI", 10);
            form.Icon = icon;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = form.MinimizeBox = false;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.TopMost = true;
            form.ShowInTaskbar = true;
            form.ClientSize = new Size(420, 150);
            var label = new Label { Text = question, AutoEllipsis = true };
            label.SetBounds(16, 16, 388, 72);
            var yes = new Button { Text = L.T("Nhận"), DialogResult = DialogResult.Yes, Tag = "fill", FlatStyle = FlatStyle.Flat };
            yes.SetBounds(196, 104, 100, 32);
            var no = new Button { Text = L.T("Từ chối"), DialogResult = DialogResult.No, FlatStyle = FlatStyle.Flat };
            no.SetBounds(304, 104, 100, 32);
            form.Controls.AddRange(new Control[] { label, yes, no });
            form.CancelButton = no; // không đặt nút mặc định để khỏi bấm nhầm Enter là nhận
            form.ResumeLayout(false);
            int left = 60;
            var timer = new Timer { Interval = 1000 };
            timer.Tick += delegate
            {
                no.Text = L.T("Từ chối (") + (--left) + ")";
                if (left <= 0) form.DialogResult = DialogResult.No;
            };
            form.Load += delegate { Theme.Apply(form); timer.Start(); };
            form.Shown += delegate { form.ActiveControl = label; form.Activate(); };
            var answer = form.ShowDialog();
            timer.Dispose();
            return answer == DialogResult.Yes;
        }
    }
}
