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
    static readonly string Data = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanShare");
    static readonly string NoMenuFlag = Path.Combine(Data, "no-context-menu");
    static readonly string HotkeyFile = Path.Combine(Data, "hotkey");
    static readonly string[] MenuKeys = { @"Software\Classes\*\shell\LanShare", @"Software\Classes\Directory\shell\LanShare" };

    public static bool ContextMenu { get { return !File.Exists(NoMenuFlag); } }

    // Thêm hoặc bỏ "Gửi tới điện thoại" khi chuột phải vào file, thư mục và trong Send to
    public static void SetContextMenu(bool on, string exe)
    {
        Directory.CreateDirectory(Data);
        if (on) File.Delete(NoMenuFlag);
        else File.WriteAllText(NoMenuFlag, "");
        DeleteSendTo();
        foreach (var path in MenuKeys)
        {
            if (!on) { Registry.CurrentUser.DeleteSubKeyTree(path, false); continue; }
            using (var key = Registry.CurrentUser.CreateSubKey(path))
            {
                key.SetValue("MUIVerb", L.T("Gửi tới điện thoại"));
                key.SetValue("Icon", exe);
                using (var command = key.CreateSubKey("command")) command.SetValue("", "\"" + exe + "\" \"%1\"");
            }
        }
        if (on) Shortcut(SendTo, exe);
    }

    // Tên lối tắt đổi theo ngôn ngữ nên xoá cả hai
    static void DeleteSendTo()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.SendTo);
        foreach (var name in new[] { SendToName, "Send to phone (LanShare).lnk" }) File.Delete(Path.Combine(folder, name));
    }

    // Phím tắt gửi clipboard: modifiers theo RegisterHotKey (1 Alt, 2 Ctrl, 4 Shift); key = 0 là tắt
    public static void GetHotkey(out int modifiers, out Keys key)
    {
        modifiers = 2 | 1;
        key = Keys.V;
        if (!File.Exists(HotkeyFile)) return;
        var part = File.ReadAllText(HotkeyFile).Split(',');
        int mods, code;
        if (part.Length == 2 && int.TryParse(part[0], out mods) && int.TryParse(part[1], out code))
        {
            modifiers = mods;
            key = (Keys)code;
        }
    }

    static void SaveHotkey(int modifiers, Keys key)
    {
        Directory.CreateDirectory(Data);
        File.WriteAllText(HotkeyFile, modifiers + "," + (int)key);
    }

    public static string HotkeyText
    {
        get
        {
            int modifiers;
            Keys key;
            GetHotkey(out modifiers, out key);
            if (key == Keys.None) return L.T("Tắt");
            var name = key >= Keys.D0 && key <= Keys.D9 ? ((int)key - (int)Keys.D0).ToString() : key.ToString();
            return ((modifiers & 2) != 0 ? "Ctrl+" : "") + ((modifiers & 1) != 0 ? "Alt+" : "")
                + ((modifiers & 4) != 0 ? "Shift+" : "") + name;
        }
    }
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LanShare";
    static readonly string AskFlag = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanShare", "ask-before-receive");

    // Việc người dùng chọn trong hộp thoại: "update", "uninstall" hoặc null
    public static string Action;
    public static bool LanguageChanged;

    public static bool AskFirst { get { return File.Exists(AskFlag); } }

    public static bool IsInstalled
    {
        get { return Same(Application.ExecutablePath, Target); }
    }

    // Bấm X thì thu xuống khay (mặc định) hay thoát
    public static bool Background { get { return !File.Exists(QuitFlag); } }

    static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

    static string SendTo
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), L.T(SendToName)); }
    }

    static bool AutoStart
    {
        get { using (var key = Registry.CurrentUser.OpenSubKey(RunKey)) return key != null && key.GetValue("LanShare") != null; }
    }

    // Hỏi người dùng rồi làm. Trả về đường dẫn bản đã cài nếu cần chuyển sang chạy bản đó.
    public static string Show(IWin32Window owner)
    {
        Action = null;
        using (var form = new Form())
        {
            form.SuspendLayout();
            form.AutoScaleDimensions = new SizeF(96, 96);
            form.AutoScaleMode = AutoScaleMode.Dpi;
            form.Text = L.T("Cài đặt LanShare");
            form.Tag = "card";
            form.Font = new Font("Segoe UI", 9.5f);
            form.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = form.MinimizeBox = false;
            form.StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
            form.ClientSize = new Size(440, 494);

            bool fresh = !IsInstalled;
            var install = Box(form, L.T("Cài vào máy này"), 16, fresh);
            if (!fresh) { install.Text = L.T("Đã cài vào máy này"); install.Enabled = false; }
            var desktop = Box(form, L.T("Tạo lối tắt ngoài Desktop"), 46, fresh);
            var menu = Box(form, L.T("Thêm vào Start menu"), 76, fresh);
            var sendTo = Box(form, L.T("Thêm \"Gửi tới điện thoại\" vào menu chuột phải"), 106, ContextMenu);
            var auto = Box(form, L.T("Khởi động cùng Windows (nằm ở khay hệ thống)"), 136, fresh || AutoStart);
            var tray = Box(form, L.T("Đóng cửa sổ thì vẫn chạy ở khay để nhận file"), 166, Background);
            var firewall = Box(form, L.T("Cho phép LanShare qua tường lửa (chỉ máy trong mạng nội bộ)"), 196,
                !FirewallAllowed(Application.ExecutablePath) || fresh);
            var note = new Label { Text = L.T("Windows sẽ hỏi quyền quản trị, hãy bấm Yes."), Tag = "sub" };
            note.SetBounds(34, 222, 390, 20);
            var ask = Box(form, L.T("Hỏi trước khi nhận file"), 248, AskFirst);
            var update = new Button { Text = L.T("Gửi bản cập nhật sang điện thoại"), DialogResult = DialogResult.Retry, FlatStyle = FlatStyle.Flat };
            update.SetBounds(16, 378, 260, 32);
            var remove = new Button { Text = L.T("Gỡ cài đặt..."), DialogResult = DialogResult.Abort, FlatStyle = FlatStyle.Flat, Enabled = File.Exists(Target) };
            remove.SetBounds(284, 378, 140, 32);
            update.Visible = remove.Visible = owner != null; // lần chạy đầu chưa có gì để cập nhật hay gỡ
            form.Controls.AddRange(new Control[] { update, remove });
            var ok = new Button { Text = L.T("Thực hiện"), DialogResult = DialogResult.OK, Tag = "fill", FlatStyle = FlatStyle.Flat };
            ok.SetBounds(228, 444, 96, 32);
            var skip = new Button { Text = L.T("Bỏ qua"), DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat };
            skip.SetBounds(332, 444, 92, 32);
            // Phím tắt và ngôn ngữ lưu ngay khi đổi, không cần bấm Thực hiện
            var keyLabel = new Label { Text = L.T("Phím tắt gửi clipboard") };
            keyLabel.SetBounds(16, 284, 200, 22);
            var keyBox = new TextBox { ReadOnly = true, Text = HotkeyText, BorderStyle = BorderStyle.FixedSingle };
            keyBox.SetBounds(228, 281, 196, 26);
            var keyHint = new Label { Text = L.T("Bấm vào ô rồi nhấn tổ hợp mới, Delete để tắt"), Tag = "sub" };
            keyHint.SetBounds(16, 310, 408, 20);
            keyBox.KeyDown += (sender, e) =>
            {
                if (e.KeyCode == Keys.Tab || e.KeyCode == Keys.Escape) return;
                e.SuppressKeyPress = e.Handled = true;
                if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey || e.KeyCode == Keys.Menu) return;
                if (e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back) SaveHotkey(0, Keys.None);
                else if (e.Control || e.Alt) // một phím trơn hay chỉ Shift sẽ cướp phím gõ bình thường
                    SaveHotkey((e.Alt ? 1 : 0) | (e.Control ? 2 : 0) | (e.Shift ? 4 : 0), e.KeyCode);
                keyBox.Text = HotkeyText;
            };
            var languageLabel = new Label { Text = "Ngôn ngữ / Language" };
            languageLabel.SetBounds(16, 340, 200, 22);
            var language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
            language.Items.AddRange(new object[] { "Tiếng Việt", "English" });
            language.SelectedIndex = L.English ? 1 : 0;
            language.SetBounds(228, 337, 196, 28);
            language.SelectedIndexChanged += delegate
            {
                L.Save(language.SelectedIndex == 1);
                LanguageChanged = (language.SelectedIndex == 1) != L.English;
            };
            form.Controls.AddRange(new Control[] { keyLabel, keyBox, keyHint, languageLabel, language });
            form.Controls.AddRange(new Control[] { note, ok, skip });
            form.AcceptButton = ok;
            form.CancelButton = skip;
            form.ResumeLayout(false);
            form.Load += delegate { Theme.Apply(form); };

            var choice = form.ShowDialog(owner);
            if (choice == DialogResult.Retry) Action = "update";
            if (choice == DialogResult.Abort) Action = "uninstall";
            if (choice != DialogResult.OK) return null;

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
                    MessageBox.Show(L.T("Không chép được app vào máy: ") + e.Message
                        + L.T("\nNếu LanShare bản cũ đang mở, hãy thoát nó rồi thử lại."), "LanShare");
                    return null;
                }
            }

            // Một mục lỗi thì vẫn làm tiếp các mục còn lại
            var errors = new List<string>();
            if (desktop.Checked) Try(errors, L.T("Lối tắt Desktop"), () => Shortcut(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "LanShare.lnk"), exe));
            if (menu.Checked) Try(errors, L.T("Start menu"), () => Shortcut(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs), "LanShare.lnk"), exe));
            Try(errors, L.T("Menu chuột phải"), () => SetContextMenu(sendTo.Checked, exe));
            Try(errors, L.T("Khởi động cùng Windows"), () =>
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (auto.Checked) key.SetValue("LanShare", "\"" + exe + "\" --tray");
                    else key.DeleteValue("LanShare", false);
                }
            });
            Try(errors, L.T("Chạy ở khay"), () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(QuitFlag));
                if (tray.Checked) File.Delete(QuitFlag);
                else File.WriteAllText(QuitFlag, "");
            });
            Try(errors, L.T("Hỏi trước khi nhận"), () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AskFlag));
                if (ask.Checked) File.WriteAllText(AskFlag, "");
                else File.Delete(AskFlag);
            });
            if (File.Exists(Target)) Try(errors, L.T("Danh sách ứng dụng"), Register);
            if (errors.Count > 0) MessageBox.Show(L.T("Một số mục chưa làm được:\n\n") + string.Join("\n", errors.ToArray()), "LanShare");
            if (firewall.Checked && !AllowFirewall(exe))
                MessageBox.Show(L.T("Chưa mở được tường lửa. Bạn có thể bấm lại trong app."), "LanShare");
            return Same(exe, Application.ExecutablePath) ? null : exe;
        }
    }

    // Hiện trong Settings > Apps để gỡ như app khác
    static void Register()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "LanShare");
            key.SetValue("DisplayVersion", LanShare.Version);
            key.SetValue("DisplayIcon", Target);
            key.SetValue("InstallLocation", Path.GetDirectoryName(Target));
            key.SetValue("UninstallString", "\"" + Target + "\" --uninstall");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }
    }

    public static bool Uninstall()
    {
        if (MessageBox.Show(L.T("Gỡ LanShare khỏi máy này?\n\nFile đã nhận và danh sách thiết bị đã lưu được giữ lại."),
                "LanShare", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        var errors = new List<string>();
        Try(errors, L.T("Lối tắt"), () =>
        {
            foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
                File.Delete(Path.Combine(Environment.GetFolderPath(folder), "LanShare.lnk"));
            DeleteSendTo();
            foreach (var path in MenuKeys) Registry.CurrentUser.DeleteSubKeyTree(path, false);
        });
        Try(errors, L.T("Khởi động cùng Windows"), () =>
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey)) key.DeleteValue("LanShare", false);
            Registry.CurrentUser.DeleteSubKey(UninstallKey, false);
        });
        if (File.Exists(Target))
        {
            Try(errors, L.T("Tường lửa (cần quyền quản trị)"), () => Elevate(Target, "--unfirewall"));
            // Exe đang chạy không tự xoá được: đợi vài giây rồi xoá đúng file đó và thư mục nếu đã trống
            Try(errors, L.T("Xoá app"), () => Process.Start(new ProcessStartInfo("cmd.exe",
                "/c ping -n 4 127.0.0.1 >nul & del /q \"" + Target + "\" & rmdir \"" + Path.GetDirectoryName(Target) + "\"")
                { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() }));
        }
        MessageBox.Show(errors.Count == 0 ? L.T("Đã gỡ LanShare.") : L.T("Đã gỡ, trừ:\n\n") + string.Join("\n", errors.ToArray()), "LanShare");
        return true;
    }

    static void Elevate(string exe, string argument)
    {
        using (var process = Process.Start(new ProcessStartInfo(exe, argument) { Verb = "runas", UseShellExecute = true }))
            process.WaitForExit();
    }

    public static int RemoveFirewall()
    {
        return Netsh("advfirewall firewall delete rule name=all dir=in program=\"" + Application.ExecutablePath + "\"");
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
