using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class MirrorCrop : Form
{
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32")] static extern int GetDpiForWindow(IntPtr window);

    readonly NumericUpDown[] edges = new NumericUpDown[4];
    readonly Label[] names = new Label[4], units = new Label[4];
    readonly Label remaining = new Label { TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(255, 143, 106) };
    readonly Button clear = MakeButton("清零"), cancel = MakeButton("取消"), confirm = MakeButton("应用");
    Font textFont;
    int dpi;

    internal MirrorCrop(MirrorViewport.PaddingPercent initial, Action<MirrorViewport.PaddingPercent> apply)
    {
        Text = "手动裁边 · AirView 悦投";
        ShowInTaskbar = MaximizeBox = MinimizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(24, 25, 29);
        ForeColor = Color.White;

        string[] labels = { "左侧", "右侧", "顶部", "底部" };
        int[] values = { initial.Left, initial.Right, initial.Top, initial.Bottom };
        for (int i = 0; i < edges.Length; i++) {
            names[i] = new Label { Text = labels[i], TextAlign = ContentAlignment.MiddleLeft };
            units[i] = new Label { Text = "%", ForeColor = Color.FromArgb(183, 186, 195), TextAlign = ContentAlignment.MiddleCenter };
            edges[i] = new NumericUpDown {
                AccessibleName = labels[i] + "裁边百分比", TabIndex = i, Maximum = 45,
                Value = Math.Max(0, Math.Min(45, values[i])), TextAlign = HorizontalAlignment.Center,
                BackColor = Color.FromArgb(41, 43, 49), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle
            };
            edges[i].ValueChanged += (s,e) => UpdateRemaining();
            Controls.AddRange(new Control[] { names[i], edges[i], units[i] });
        }
        UpdateRemaining();
        clear.TabIndex = 4; cancel.TabIndex = 5; confirm.TabIndex = 6;
        clear.BackColor = BackColor;
        confirm.BackColor = Color.FromArgb(220, 75, 37);
        confirm.FlatAppearance.MouseOverBackColor = Color.FromArgb(244, 93, 53);
        clear.Click += (s,e) => { foreach (var edge in edges) edge.Value = 0; };
        cancel.Click += (s,e) => Close();
        confirm.Click += (s,e) => {
            var result = ReadEdges();
            Close();
            apply(result);
        };
        Controls.AddRange(new Control[] { remaining, clear, cancel, confirm });
        AcceptButton = confirm;
        CancelButton = cancel;
    }

    static Button MakeButton(string text)
    {
        var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(46, 48, 55), Cursor = Cursors.Hand };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(60, 62, 70);
        return button;
    }

    MirrorViewport.PaddingPercent ReadEdges()
    {
        return new MirrorViewport.PaddingPercent { Left = (int)edges[0].Value, Right = (int)edges[1].Value,
            Top = (int)edges[2].Value, Bottom = (int)edges[3].Value };
    }

    void UpdateRemaining()
    {
        var p = ReadEdges();
        remaining.Text = String.Format("保留宽度 {0}%   ·   保留高度 {1}%", 100 - p.Left - p.Right, 100 - p.Top - p.Bottom);
    }

    int Px(int n) { return (n * dpi + 48) / 96; }

    void Arrange(int scale)
    {
        if (dpi == scale) return;
        dpi = scale;
        SuspendLayout();
        Font old = textFont;
        Font = textFont = new Font("Microsoft YaHei UI", Px(14), GraphicsUnit.Pixel);
        if (old != null) old.Dispose();
        ClientSize = new Size(Px(390), Px(210));
        remaining.SetBounds(Px(24), Px(14), Px(342), Px(26));
        for (int i = 0; i < edges.Length; i++) {
            int x = Px(24 + i % 2 * 183), y = Px(50 + i / 2 * 45);
            names[i].SetBounds(x, y, Px(45), Px(32));
            edges[i].SetBounds(x + Px(46), y + (Px(32) - edges[i].PreferredHeight) / 2, Px(82), edges[i].PreferredHeight);
            units[i].SetBounds(x + Px(130), y, Px(26), Px(32));
        }
        clear.SetBounds(Px(16), Px(154), Px(56), Px(34));
        cancel.SetBounds(Px(184), Px(154), Px(86), Px(34));
        confirm.SetBounds(Px(280), Px(154), Px(86), Px(34));
        ResumeLayout();
    }

    protected override void OnLoad(EventArgs e)
    {
        if (Owner != null) Icon = Owner.Icon;
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        Rectangle area = Screen.FromControl(Owner ?? this).WorkingArea;
        Rectangle anchor = Owner == null ? area : Owner.Bounds;
        Location = area.Location;
        Arrange(GetDpiForWindow(Handle));
        Location = new Point(Math.Max(area.Left, Math.Min(area.Right - Width, anchor.Left + (anchor.Width - Width) / 2)),
            Math.Max(area.Top, Math.Min(area.Bottom - Height, anchor.Top + (anchor.Height - Height) / 2)));
        base.OnLoad(e);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_DPICHANGED = 0x02e0;
        if (m.Msg == WM_DPICHANGED && dpi != 0) {
            Location = new Point(Marshal.ReadInt32(m.LParam), Marshal.ReadInt32(m.LParam, 4));
            Arrange(m.WParam.ToInt32() & 0xffff);
            return;
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && textFont != null) { textFont.Dispose(); textFont = null; }
    }
}
