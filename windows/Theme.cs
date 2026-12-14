using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Màu sáng/tối. Vai trò màu của mỗi control được ghi trong Tag.
static class Theme
{
    public static readonly string[] Names = { L.T("Theo hệ thống"), L.T("Sáng"), L.T("Tối") };

    public static bool Dark;
    public static Color Bg, Card, Text, Sub, Accent, Soft, Field, Line, Danger, DangerSoft;
    public static readonly Color Fill = Color.FromArgb(14, 143, 58);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr window, string app, string ids);
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static void Use(int choice)
    {
        Dark = choice == 2 || (choice == 0 && SystemIsDark());
        Bg = Hex(Dark ? 0x101412 : 0xF6F8F6);
        Card = Hex(Dark ? 0x1B211D : 0xFFFFFF);
        Text = Hex(Dark ? 0xF1F5F2 : 0x16181D);
        Sub = Hex(Dark ? 0x9AA6A0 : 0x6B7280);
        Accent = Hex(Dark ? 0x4CCB7A : 0x0E8F3A);
        Soft = Hex(Dark ? 0x203527 : 0xE8F6EB);
        Field = Hex(Dark ? 0x161B18 : 0xFFFFFF);
        Line = Hex(Dark ? 0x2C3530 : 0xE5E7EB);
        Danger = Hex(Dark ? 0xFF8A80 : 0xB42318);
        DangerSoft = Hex(Dark ? 0x3A1F1D : 0xFDECEA);
    }

    static Color Hex(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }

    static bool SystemIsDark()
    {
        var value = Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
        return value is int && (int)value == 0;
    }

    public static void Apply(Form form)
    {
        var role = form.Tag as string;
        form.BackColor = role == "card" ? Card : Bg;
        form.ForeColor = Text;
        int dark = Dark ? 1 : 0;
        DwmSetWindowAttribute(form.Handle, 20, ref dark, 4); // thanh tiêu đề tối
        foreach (Control child in form.Controls) Paint(child);
        form.Invalidate(true);
    }

    static void Paint(Control control)
    {
        var role = control.Tag as string;
        if (control is Button)
        {
            control.BackColor = role == "fill" ? Fill : role == "danger" ? DangerSoft : Soft;
            control.ForeColor = role == "fill" ? Color.White : role == "danger" ? Danger : Accent;
        }
        else if (control is TextBox || control is ComboBox || control is ListView)
        {
            control.BackColor = Field;
            control.ForeColor = Text;
            Native(control, control is ComboBox ? (Dark ? "DarkMode_CFD" : "CFD") : (Dark ? "DarkMode_Explorer" : "Explorer"));
        }
        else if (control is ListBox)
        {
            control.BackColor = Card;
            control.ForeColor = Sub;
            Native(control, Dark ? "DarkMode_Explorer" : "Explorer");
        }
        else if (control is Panel)
            control.BackColor = role == "card" ? Card : Bg;
        else if (control is Label)
        {
            if (role == "line") control.BackColor = Line;
            else if (role == "empty") control.BackColor = Field;
            control.ForeColor = role == "sub" || role == "empty" ? Sub : role == "accent" ? Accent : Text;
        }
        else if (control is CheckBox)
            control.ForeColor = Text;
        foreach (Control child in control.Controls) Paint(child);
    }

    static void Native(Control control, string name)
    {
        // Gán ngay khi control đã có cửa sổ, hoặc đợi tới lúc đó
        if (control.IsHandleCreated) SetWindowTheme(control.Handle, name, null);
        else control.HandleCreated += delegate { SetWindowTheme(control.Handle, name, null); };
    }

    // Menu chuột phải theo cùng bảng màu
    public static void Apply(ContextMenuStrip menu)
    {
        menu.Renderer = new ToolStripProfessionalRenderer(new MenuColors());
        foreach (ToolStripItem item in menu.Items) item.ForeColor = Text;
        menu.ShowImageMargin = false;
    }

    class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Card; } }
        public override Color MenuItemSelected { get { return Soft; } }
        public override Color MenuItemBorder { get { return Soft; } }
        public override Color MenuBorder { get { return Line; } }
    }
}
