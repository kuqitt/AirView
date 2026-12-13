using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// All coordinates before rotation refer to the upright decoded image. Neither
// the dimensions of the desktop nor the orientation of a movie imply rotation.
internal sealed class MirrorViewport
{
    internal string Mode { get; private set; }
    internal int Angle { get; private set; }
    internal int Zoom { get; private set; }
    internal Rectangle Region { get; private set; }
    internal Size Size { get { return Angle % 180 == 0 ? Region.Size : new Size(Region.Height, Region.Width); } }
    internal PaddingPercent Crop;
    internal struct PaddingPercent { internal int Left, Top, Right, Bottom; }
    Rectangle canvas, detected;
    Point pan;

    internal MirrorViewport() { Select("smart"); }

    internal void Frame(Size size, Rectangle active)
    {
        if (canvas.Size != size) {
            canvas = new Rectangle(Point.Empty, size);
            pan = Point.Empty;
        }
        detected = active.IsEmpty || !canvas.Contains(active) ? canvas : active;
        switch (Mode) {
            case "original": Region = canvas; break;
            case "manual": Region = Rectangle.FromLTRB(size.Width * Crop.Left / 100, size.Height * Crop.Top / 100,
                size.Width - size.Width * Crop.Right / 100, size.Height - size.Height * Crop.Bottom / 100); break;
            default: Region = detected; break;
        }
    }

    internal PaddingPercent CurrentCrop()
    {
        if (Mode == "manual" || canvas.IsEmpty) return Crop;
        return new PaddingPercent { Left = Math.Min(45, Region.Left * 100 / canvas.Width),
                Right = Math.Min(45, (canvas.Right - Region.Right) * 100 / canvas.Width),
                Top = Math.Min(45, Region.Top * 100 / canvas.Height),
                Bottom = Math.Min(45, (canvas.Bottom - Region.Bottom) * 100 / canvas.Height) };
    }

    internal void Select(string mode)
    {
        if (mode == "manual" && Mode == mode) return;
        Crop = mode == "manual" ? CurrentCrop() : new PaddingPercent();
        if (mode == "reset") { Angle = 0; mode = "smart"; }
        Mode = mode; Zoom = 100; pan = Point.Empty;
        Frame(canvas.Size, detected);
    }

    internal void SetCrop(PaddingPercent crop)
    {
        Mode = "manual"; Crop = crop; pan = Point.Empty;
        Frame(canvas.Size, detected);
    }

    internal void Scale(int delta)
    {
        Select("manual");
        Zoom = Math.Max(50, Math.Min(400, Zoom + delta));
    }

    internal void Rotate() { Angle = (Angle + 90) % 360; pan = Point.Empty; }
    internal void Pan(int x, int y) { pan.Offset(x, y); }

    static int Clamp(int value, int overflow)
    {
        int bound = Math.Max(0, overflow / 2);
        return Math.Max(-bound, Math.Min(bound, value));
    }

    // Clip in destination space, then map the visible portion back to source
    // coordinates. Even at 400% or on an ultrawide monitor we only draw the view.
    void Layout(Rectangle area, out Rectangle src, out Rectangle dst)
    {
        double x = (double)area.Width / Size.Width, y = (double)area.Height / Size.Height;
        double scale = (Mode == "fill" ? Math.Max(x, y) : Math.Min(x, y)) * Zoom / 100;
        int w = Math.Max(1, (int)Math.Round(Size.Width * scale));
        int h = Math.Max(1, (int)Math.Round(Size.Height * scale));
        pan = new Point(Clamp(pan.X, w - area.Width), Clamp(pan.Y, h - area.Height));
        var box = new Rectangle(area.X + (area.Width - w) / 2 + pan.X, area.Y + (area.Height - h) / 2 + pan.Y, w, h);
        dst = Rectangle.Intersect(box, area);
        int l = (int)((long)(dst.Left - box.Left) * Size.Width / w), r = (int)((long)(box.Right - dst.Right) * Size.Width / w);
        int t = (int)((long)(dst.Top - box.Top) * Size.Height / h), b = (int)((long)(box.Bottom - dst.Bottom) * Size.Height / h);
        for (int i = 0; i < Angle; i += 90) { int old = l; l = t; t = r; r = b; b = old; }
        src = Rectangle.FromLTRB(Region.Left + l, Region.Top + t, Region.Right - r, Region.Bottom - b);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Dib { internal int length, width, height; internal short planes, bits; internal int format, bytes, x, y, colors, important; }
    [DllImport("gdi32.dll")] static extern int StretchDIBits(IntPtr dc, int x, int y, int w, int h,
        int sx, int sy, int sw, int sh, IntPtr pixels, ref Dib info, int usage, int op);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);

    internal void Paint(Graphics g, Rectangle area, MirrorFrames frames)
    {
        if (Region.IsEmpty || frames.Image == null || area.Width <= 0 || area.Height <= 0) return;
        Rectangle src, dst;
        Layout(area, out src, out dst);
        if (Angle == 0) {
            var dib = new Dib { length = 40, width = canvas.Width, height = -canvas.Height, planes = 1, bits = 32 };
            IntPtr dc = g.GetHdc();
            try {
                int old = SetStretchBltMode(dc, 4); // HALFTONE
                int rows = StretchDIBits(dc, dst.X, dst.Y, dst.Width, dst.Height, src.X, src.Y, src.Width, src.Height,
                    frames.Pixels, ref dib, 0, 0x00CC0020);
                SetStretchBltMode(dc, old);
                if (rows > 0) return;
            } finally { g.ReleaseHdc(dc); }
        }
        Draw(g, frames.Image, src, dst);
    }

    void Draw(Graphics g, Bitmap image, Rectangle src, Rectangle dst)
    {
        var state = g.Save();
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.TranslateTransform(Angle == 90 || Angle == 180 ? dst.Right : dst.X, Angle >= 180 ? dst.Bottom : dst.Y);
        g.RotateTransform(Angle);
        var size = Angle % 180 == 0 ? dst.Size : new Size(dst.Height, dst.Width);
        g.DrawImage(image, new Rectangle(Point.Empty, size), src, GraphicsUnit.Pixel);
        g.Restore(state);
    }

    internal Bitmap Snapshot(Rectangle area, Bitmap image)
    {
        Rectangle src, dst;
        Layout(area, out src, out dst);
        Size size = Angle % 180 == 0 ? src.Size : new Size(src.Height, src.Width);
        var copy = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(copy)) Draw(g, image, src, new Rectangle(Point.Empty, size));
        return copy;
    }
}
