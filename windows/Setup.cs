using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

// Cài đặt vào máy (không cần bộ cài riêng), tuỳ chọn chạy nền và quản lý luật tường lửa
static class Setup
{
    static readonly string Target = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LanShare", "LanShare.exe");
    static readonly string QuitFlag = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanShare", "quit-on-close");
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string SendToName = "Gửi tới điện thoại (LanShare).lnk";

    public static bool IsInstalled
    {
        get { return Same(Application.ExecutablePath, Target); }
    }

    // Bấm X thì thu xuống khay (mặc định) hay thoát
    public static bool Background { get { return !File.Exists(QuitFlag); } }

    static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

    static string SendTo
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), SendToName); }
    }

    static bool AutoStart
    {
        get { using (var key = Registry.CurrentUser.OpenSubKey(RunKey)) return key != null && key.GetValue("LanShare") != null; }
    }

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
            form.ClientSize = new Size(440, 318);

            bool fresh = !IsInstalled;
            var install = Box(form, "Cài vào máy này", 16, fresh);
            if (!fresh) { install.Text = "Đã cài vào máy này"; install.Enabled = false; }
            var desktop = Box(form, "Tạo lối tắt ngoài Desktop", 46, fresh);
            var menu = Box(form, "Thêm vào Start menu", 76, fresh);
            var sendTo = Box(form, "Thêm \"Gửi tới điện thoại\" vào menu chuột phải (Send to)", 106, fresh || File.Exists(SendTo));
            var auto = Box(form, "Khởi động cùng Windows (nằm ở khay hệ thống)", 136, fresh || AutoStart);
            var tray = Box(form, "Đóng cửa sổ thì vẫn chạy ở khay để nhận file", 166, Background);
            var firewall = Box(form, "Cho phép LanShare qua tường lửa (chỉ máy trong mạng nội bộ)", 196, true);
            var note = new Label { Text = "Windows sẽ hỏi quyền quản trị, hãy bấm Yes.", Tag = "sub" };
            note.SetBounds(34, 222, 390, 20);
            var ok = new Button { Text = "Thực hiện", DialogResult = DialogResult.OK, Tag = "fill", FlatStyle = FlatStyle.Flat };
            ok.SetBounds(228, 268, 96, 32);
            var skip = new Button { Text = "Bỏ qua", DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat };
            skip.SetBounds(332, 268, 92, 32);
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
                if (desktop.Checked) Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "LanShare.lnk"), exe);
                if (menu.Checked) Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "LanShare.lnk"), exe);
                if (sendTo.Checked) Shortcut(SendTo, exe);
                else File.Delete(SendTo);
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (auto.Checked) key.SetValue("LanShare", "\"" + exe + "\" --tray");
                    else key.DeleteValue("LanShare", false);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(QuitFlag));
                if (tray.Checked) File.Delete(QuitFlag);
                else File.WriteAllText(QuitFlag, "");
            }
            catch (Exception e)
            {
                MessageBox.Show("Cài đặt lỗi: " + e.Message + "\nNếu LanShare bản cũ đang mở, hãy thoát nó rồi thử lại.", "LanShare");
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

    static void Shortcut(string link, string exe)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        var shortcut = shell.CreateShortcut(link);
        shortcut.TargetPath = exe;
        shortcut.WorkingDirectory = Path.GetDirectoryName(exe);
        shortcut.Save();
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
