using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// An unowned window stays visible when the player's window is hidden in the tray.
internal sealed class PairingPrompt : Form
{
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32")] static extern int GetDpiForWindow(IntPtr window);
    readonly Label digits;
    readonly Font codeFont = new Font("Segoe UI", 46, FontStyle.Bold);
    readonly Font textFont = new Font("Microsoft YaHei UI", 11);

    internal PairingPrompt(Form player, string receiver, Screen screen)
    {
        Text = "AirPlay 验证码 · 悦投";
        Icon = player.Icon;
        ShowInTaskbar = false;
        TopMost = true;
        MaximizeBox = MinimizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(24, 25, 29);
        ForeColor = Color.White;
        Font = textFont;
        AutoScaleMode = AutoScaleMode.None;
        var area = screen.WorkingArea;
        Location = area.Location;
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        int dpi = GetDpiForWindow(Handle);
        int width = Math.Min(area.Width - (Width - ClientSize.Width), 424 * dpi / 96);
        int height = Math.Min(area.Height - (Height - ClientSize.Height), 196 * dpi / 96);
        ClientSize = new Size(width, height);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        var label = new Label { Text = receiver, TextAlign = ContentAlignment.BottomCenter,
            UseMnemonic = false, AutoEllipsis = true, ForeColor = Color.FromArgb(194, 196, 205),
            Dock = DockStyle.Top, Height = height / 5 };
        digits = new Label { Font = codeFont, TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.FromArgb(255, 129, 89), Dock = DockStyle.Fill };
        var hint = new Label { Text = "在 iPhone 或 iPad 上输入这四位数字", Dock = DockStyle.Bottom,
            TextAlign = ContentAlignment.TopCenter, Height = height / 4 };
        Controls.AddRange(new Control[] { digits, label, hint });
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    internal void Display(string pin)
    {
        digits.Text = pin;
        if (!Visible) Show();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { codeFont.Dispose(); textFont.Dispose(); }
    }
}
