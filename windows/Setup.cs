using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

// Cài đặt vào máy (không cần bộ cài riêng) và quản lý luật tường lửa
static class Setup
{
    static readonly string Target = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LanShare", "LanShare.exe");

    public static bool IsInstalled
    {
        get { return Same(Application.ExecutablePath, Target); }
    }

    static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

    // Hỏi người dùng rồi làm. Trả về đường dẫn bản đã cài nếu cần chuyển sang chạy bản đó.
    public static string Show(IWin32Window owner)
    {
        using (var form = new Form())
        {
            form.SuspendLayout();
            form.AutoScaleDimensions = new SizeF(96, 96);
            form.AutoScaleMode = AutoScaleMode.Dpi;
            form.Text = "Cài đặt LanShare";
            form.Tag = "card";
            form.Font = new Font("Segoe UI", 9.5f);
            form.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = form.MinimizeBox = false;
            form.StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
            form.ClientSize = new Size(440, 228);

            var install = Box(form, "Cài vào máy này", 16, !IsInstalled);
            if (IsInstalled) { install.Text = "Đã cài vào máy này"; install.Enabled = false; }
            var desktop = Box(form, "Tạo lối tắt ngoài Desktop", 46, !IsInstalled);
            var menu = Box(form, "Thêm vào Start menu", 76, !IsInstalled);
            var firewall = Box(form, "Cho phép LanShare qua tường lửa (chỉ máy trong mạng nội bộ)", 106, true);
            var note = new Label { Text = "Windows sẽ hỏi quyền quản trị, hãy bấm Yes.", Tag = "sub" };
            note.SetBounds(34, 132, 390, 20);
            var ok = new Button { Text = "Thực hiện", DialogResult = DialogResult.OK, Tag = "fill", FlatStyle = FlatStyle.Flat };
            ok.SetBounds(228, 178, 96, 32);
            var skip = new Button { Text = "Bỏ qua", DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat };
            skip.SetBounds(332, 178, 92, 32);
            form.Controls.AddRange(new Control[] { note, ok, skip });
            form.AcceptButton = ok;
            form.CancelButton = skip;
            form.ResumeLayout(false);
            form.Load += delegate { Theme.Apply(form); };

            if (form.ShowDialog(owner) != DialogResult.OK) return null;

            var exe = Application.ExecutablePath;
            try
            {
                if (install.Checked && !IsInstalled)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Target));
                    File.Copy(exe, Target, true);
                    exe = Target;
                }
                if (desktop.Checked) Shortcut(Environment.SpecialFolder.DesktopDirectory, exe);
                if (menu.Checked) Shortcut(Environment.SpecialFolder.Programs, exe);
            }
            catch (Exception e)
            {
                MessageBox.Show("Cài đặt lỗi: " + e.Message + "\nNếu LanShare bản cũ đang mở, hãy đóng rồi thử lại.", "LanShare");
                return null;
            }
            if (firewall.Checked && !AllowFirewall(exe))
                MessageBox.Show("Chưa mở được tường lửa. Bạn có thể bấm lại trong app.", "LanShare");
            return Same(exe, Application.ExecutablePath) ? null : exe;
        }
    }

    static CheckBox Box(Form form, string text, int y, bool on)
    {
        var box = new CheckBox { Text = text, Checked = on };
        box.SetBounds(16, y, 420, 24);
        form.Controls.Add(box);
        return box;
    }

    static void Shortcut(Environment.SpecialFolder folder, string exe)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        var link = shell.CreateShortcut(Path.Combine(Environment.GetFolderPath(folder), "LanShare.lnk"));
        link.TargetPath = exe;
        link.WorkingDirectory = Path.GetDirectoryName(exe);
        link.Save();
    }

    // Chạy exe đó với quyền quản trị (hộp thoại UAC) để tự thêm luật cho chính nó
    public static bool AllowFirewall(string exe)
    {
        try
        {
            using (var process = Process.Start(new ProcessStartInfo(exe, "--firewall") { Verb = "runas", UseShellExecute = true }))
            {
                process.WaitForExit();
                return process.ExitCode == 0;
            }
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // người dùng bấm No
    }

    // Phần chạy với quyền quản trị: bỏ luật cũ (kể cả luật chặn) rồi chỉ cho phép mạng nội bộ
    public static int ApplyFirewall()
    {
        var program = "program=\"" + Application.ExecutablePath + "\"";
        Netsh("advfirewall firewall delete rule name=all dir=in " + program); // lỗi nếu chưa có luật: bỏ qua
        return Netsh("advfirewall firewall add rule name=LanShare dir=in action=allow enable=yes "
            + "profile=private,public remoteip=localsubnet " + program);
    }

    static int Netsh(string arguments)
    {
        var path = Path.Combine(Environment.SystemDirectory, "netsh.exe");
        using (var process = Process.Start(new ProcessStartInfo(path, arguments) { CreateNoWindow = true, UseShellExecute = false }))
        {
            process.WaitForExit();
            return process.ExitCode;
        }
    }

    // Đọc luật hiện có (không cần quyền quản trị)
    public static bool FirewallAllowed(string exe)
    {
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2"));
            bool allowed = false;
            foreach (dynamic rule in policy.Rules)
            {
                string app = rule.ApplicationName;
                if (app == null || !Same(app, exe) || (int)rule.Direction != 1 || !(bool)rule.Enabled) continue;
                if ((int)rule.Action == 0) return false;
                allowed = true;
            }
            return allowed;
        }
        catch (Exception) { return true; } // không đọc được thì đừng cảnh báo sai
    }
}
