using System;
using System.Drawing;
using System.Runtime.InteropServices;

// Lấy ảnh thu nhỏ (ảnh, video, PDF...) hoặc icon của file từ chính Windows
static class Shell
{
    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int type, width, height, widthBytes; public ushort planes, bits; public IntPtr data; }

    [StructLayout(LayoutKind.Sequential)]
    struct BLEND { public byte op, flags, alpha, format; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, out IShellItemImageFactory item);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr obj, int size, out BITMAP bitmap);
    [DllImport("msimg32.dll")]
    static extern bool AlphaBlend(IntPtr to, int x, int y, int w, int h, IntPtr from, int sx, int sy, int sw, int sh, BLEND blend);

    public static Bitmap Thumbnail(string path, Size size, Color background)
    {
        try
        {
            var id = typeof(IShellItemImageFactory).GUID;
            IShellItemImageFactory item;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out item) != 0) return null;
            IntPtr handle;
            int result = item.GetImage(new SIZE { cx = size.Width, cy = size.Height }, 0, out handle);
            Marshal.ReleaseComObject(item);
            if (result != 0) return null;

            BITMAP info;
            GetObject(handle, Marshal.SizeOf(typeof(BITMAP)), out info);
            var canvas = new Bitmap(size.Width, size.Height);
            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(background);
                var to = g.GetHdc();
                var from = CreateCompatibleDC(to);
                var old = SelectObject(from, handle);
                int w = info.width, h = Math.Abs(info.height);
                AlphaBlend(to, (size.Width - w) / 2, (size.Height - h) / 2, w, h, from, 0, 0, w, h,
                    new BLEND { alpha = 255, format = 1 });
                SelectObject(from, old);
                DeleteDC(from);
                g.ReleaseHdc(to);
            }
            DeleteObject(handle);
            return canvas;
        }
        catch (Exception) { return null; }
    }
}
