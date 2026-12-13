using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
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
            if (install.Checked && !IsInstalled)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Target));
                    File.Copy(exe, Target, true);
                    exe = Target;
                }
                catch (Exception e)
                {
                    MessageBox.Show("Không chép được app vào máy: " + e.Message
                        + "\nNếu LanShare bản cũ đang mở, hãy thoát nó rồi thử lại.", "LanShare");
                    return null;
                }
            }

            // Một mục lỗi thì vẫn làm tiếp các mục còn lại
            var errors = new List<string>();
            if (desktop.Checked) Try(errors, "Lối tắt Desktop", () => Shortcut(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "LanShare.lnk"), exe));
            if (menu.Checked) Try(errors, "Start menu", () => Shortcut(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs), "LanShare.lnk"), exe));
            Try(errors, "Menu Send to", () =>
            {
                if (sendTo.Checked) Shortcut(SendTo, exe);
                else File.Delete(SendTo);
            });
            Try(errors, "Khởi động cùng Windows", () =>
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (auto.Checked) key.SetValue("LanShare", "\"" + exe + "\" --tray");
                    else key.DeleteValue("LanShare", false);
                }
            });
            Try(errors, "Chạy ở khay", () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(QuitFlag));
                if (tray.Checked) File.Delete(QuitFlag);
                else File.WriteAllText(QuitFlag, "");
            });
            if (errors.Count > 0) MessageBox.Show("Một số mục chưa làm được:\n\n" + string.Join("\n", errors.ToArray()), "LanShare");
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

    static void Try(List<string> errors, string what, Action action)
    {
        try { action(); }
        catch (Exception e) { errors.Add(what + ": " + e.Message); }
    }

    // Dùng IShellLinkW: WScript.Shell không lưu được lối tắt có tên tiếng Việt
    static void Shortcut(string link, string exe)
    {
        var shortcut = (IShellLink)new ShellLink();
        shortcut.SetPath(exe);
        shortcut.SetWorkingDirectory(Path.GetDirectoryName(exe));
        ((System.Runtime.InteropServices.ComTypes.IPersistFile)shortcut).Save(link, true);
        Marshal.ReleaseComObject(shortcut);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    // Phải khai đủ các hàm đứng trước theo đúng thứ tự của giao diện COM
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink
    {
        void GetPath();
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        void GetIconLocation();
        void SetIconLocation();
        void SetRelativePath();
        void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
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
