using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

// Child controls of the mirror itself: they never appear in the captured video.
internal sealed class MirrorChrome : IDisposable
{
    static readonly Color PanelColor = Color.FromArgb(28, 29, 34);
    static readonly Color Hover = Color.FromArgb(53, 54, 61);
    static readonly Color Accent = Color.FromArgb(255, 128, 89);
    static readonly Color Selected = Color.FromArgb(83, 49, 42);
    static readonly Color Danger = Color.FromArgb(176, 56, 44);
    static readonly string[] Modes = { "smart", "original", "fill", "manual" };
    static readonly string[] ModeNames = { "智能适配", "原始比例", "填满屏幕", "手动调整" };

    readonly Form host;
    readonly string root = Path.GetDirectoryName(typeof(MirrorChrome).Assembly.Location);
    readonly Action<string> command;
    readonly Panel header = new Panel { BackColor = Color.FromArgb(22, 23, 27) };
    readonly Panel bar = new Panel { BackColor = PanelColor };
    readonly PictureBox brand = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom };
    readonly Label title = Caption(), toast = Caption();
    readonly ToolTip tips = new ToolTip { InitialDelay = 400, ReshowDelay = 100, ShowAlways = true };
    readonly Timer timer = new Timer { Interval = 150 };
    readonly Dictionary<string, Image> icons = new Dictionary<string, Image>();
    readonly Dictionary<string, Button> buttons = new Dictionary<string, Button>();
    readonly VolumeSlider slider = new VolumeSlider();
    readonly List<string> overflow = new List<string>();
    ContextMenuStrip menu;
    Font font;
    Size layoutSize;
    FormWindowState layoutState;
    int dpi, lastMove, toastTime, volume = 100, mode, angle, zoom = 100;
    bool full, mini, pinned, muted, disposed;

    static Label Caption() {
        return new Label { ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, UseMnemonic = false, TabStop = false };
    }

    internal MirrorChrome(Form host, Action<string> command) {
        this.host = host;
        this.command = command;
        host.BackColor = Color.Black;
        host.Controls.AddRange(new Control[] { toast, header, bar });
        header.Controls.AddRange(new Control[] { brand, title });
        toast.BackColor = PanelColor;
        toast.TextAlign = ContentAlignment.MiddleCenter;
        toast.Visible = false;
        foreach (Control c in new Control[] { header, brand, title }) c.MouseDown += Drag;
        foreach (string key in new[] { "pin", "minimize", "maximize", "close" }) Add(header, key);
        foreach (string key in new[] { "mute", "ratio", "rotate", "capture", "hide", "mini", "more", "fullscreen", "disconnect" }) Add(bar, key);
        bar.Controls.Add(slider);
        slider.Changed = n => command("volume:" + n);
        tips.SetToolTip(slider, "调整镜像音量");
        timer.Tick += Tick;
        host.VisibleChanged += Visibility;
        UpdateState("", "smart", false, 100, false, 0, 100);
        Arrange(false, false, 96);
        Reveal();
    }

    int Px(int value) { return (value * dpi + 48) / 96; }
    internal int HeaderHeight { get { return full || mini ? 0 : Px(42); } }
    internal bool Interacting {
        get {
            if (disposed || !host.Visible) return false;
            Point pt = host.PointToClient(Cursor.Position);
            return (menu != null && menu.Visible) || slider.Capture ||
                (header.Visible && header.Bounds.Contains(pt)) || (bar.Visible && bar.Bounds.Contains(pt));
        }
    }

    void Drag(object sender, MouseEventArgs e) {
        if (e.Button != MouseButtons.Left) return;
        if (e.Clicks == 2) command(full ? "fullscreen" : mini ? "mini" : "maximize");
        else if (!full) command("drag");
    }

    sealed class ToolButton : Button {
        public ToolButton() {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseOverBackColor = Hover;
            TextImageRelation = TextImageRelation.ImageBeforeText;
            ForeColor = Color.White;
            Cursor = Cursors.Hand;
            UseMnemonic = TabStop = false;
        }
    }

    void Add(Panel panel, string key) {
        var button = new ToolButton { Name = key };
        if (key == "close" || key == "disconnect") button.FlatAppearance.MouseOverBackColor = Danger;
        button.Click += (s,e) => {
            Reveal();
            if (key == "ratio" || key == "more") OpenMenu(button);
            else if (key == "maximize" && (mini || full)) command(mini ? "mini" : "fullscreen");
            else command(key == "close" ? "disconnect" : key);
        };
        panel.Controls.Add(button);
        buttons.Add(key, button);
    }

    // Use the same original raster artwork as the WebView player, scaled once per DPI.
    Image Artwork(string name, int size) {
        Image image;
        string key = name + ":" + Px(size);
        if (!icons.TryGetValue(key, out image)) {
            string path = Path.Combine(root, name == "airview" ? "art" : "lucide", name + ".png");
            if (File.Exists(path)) {
                using (var source = Image.FromFile(path)) {
                    image = new Bitmap(Px(size), Px(size));
                    using (var g = Graphics.FromImage(image)) {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(source, new Rectangle(Point.Empty, image.Size));
                    }
                }
            }
            icons.Add(key, image);
        }
        return image;
    }

    void SetButton(string key, string icon, string text, bool selected = false) {
        Button b = buttons[key];
        Image image = Artwork(icon, b.Parent == header ? 16 : 19);
        if (b.Image != image) b.Image = image;
        if (image == null) b.Text = text.Substring(0, 2);
        if (b.AccessibleName != text) {
            b.AccessibleName = text;
            tips.SetToolTip(b, text);
        }
        b.BackColor = selected ? Selected : key == "disconnect" ? Color.FromArgb(71, 40, 41) : b.Parent.BackColor;
    }

    void RefreshButtons() {
        if (dpi == 0) return;
        bool restore = full || mini || host.WindowState == FormWindowState.Maximized;
        SetButton("pin", pinned ? "pin-off" : "push_pin", pinned ? "取消置顶  T" : "窗口置顶  T", pinned);
        SetButton("minimize", "remove", "最小化");
        SetButton("maximize", restore ? "filter_none" : "crop_square", restore ? "还原窗口" : "最大化");
        SetButton("close", "close", "断开本次投屏");
        SetButton("mute", muted || volume == 0 ? "volume_off" : "volume_up", (muted ? "取消静音" : "静音") + "  M  ·  " + volume + "%", muted);
        SetButton("ratio", mode == 0 ? "scan-line" : "crop", "画面比例 · " + ModeNames[mode] + "  " + zoom + "%");
        SetButton("rotate", "rotate-cw", "顺时针旋转  R  ·  " + angle + "°", angle != 0);
        SetButton("capture", "image", "保存当前画面  Ctrl + S");
        SetButton("hide", "visibility_off", "遮屏，保留声音  Ctrl + H");
        SetButton("mini", mini ? "open_in_new" : "picture-in-picture-2", mini ? "退出小窗  P" : "悬浮小窗  P", mini);
        SetButton("more", "more_horiz", "更多操作");
        SetButton("fullscreen", full ? "fullscreen_exit" : "fullscreen", full ? "退出全屏  Esc" : "全屏  F");
        SetButton("disconnect", "link_off", "断开本次投屏");
        if (buttons["ratio"].Text.Length != 0) buttons["ratio"].Text = " " + ModeNames[mode];
        slider.Level(volume, muted);
    }

    internal void UpdateState(string device, string mode, bool pinned, int volume, bool muted, int angle, int zoom) {
        if (disposed) return;
        string caption = "AirView 悦投 · " + (String.IsNullOrWhiteSpace(device) ? "屏幕镜像" : device);
        if (title.Text != caption) host.Text = title.Text = caption;
        int nextMode = Math.Max(0, Array.IndexOf(Modes, mode));
        volume = Math.Max(0, Math.Min(100, volume));
        if (this.mode == nextMode && this.pinned == pinned && this.volume == volume && this.muted == muted && this.angle == angle && this.zoom == zoom) return;
        this.mode = nextMode;
        this.pinned = pinned;
        this.volume = volume;
        this.muted = muted;
        this.angle = angle;
        this.zoom = zoom;
        RefreshButtons();
    }

    static void Round(Control control, int radius) {
        int d = Math.Min(radius * 2, Math.Min(control.Width, control.Height));
        if (d <= 0) return;
        using (var path = new GraphicsPath()) {
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(control.Width - d, 0, d, d, 270, 90);
            path.AddArc(control.Width - d, control.Height - d, d, d, 0, 90);
            path.AddArc(0, control.Height - d, d, d, 90, 90);
            path.CloseFigure();
            control.Region = new Region(path);
        }
    }

    internal void Arrange(bool fullscreen, bool mini, int dpi) {
        if (disposed) return;
        dpi = Math.Max(72, dpi);
        if (full == fullscreen && this.mini == mini && this.dpi == dpi && layoutSize == host.ClientSize && layoutState == host.WindowState) return;
        layoutSize = host.ClientSize;
        layoutState = host.WindowState;
        if (full != fullscreen || this.mini != mini) Reveal();
        full = fullscreen;
        this.mini = mini;
        if (this.dpi != dpi || font == null) {
            this.dpi = dpi;
            if (menu != null) menu.Close();
            Font old = font;
            font = new Font("Microsoft YaHei UI", Px(13), GraphicsUnit.Pixel);
            header.Font = bar.Font = toast.Font = font;
            brand.Image = Artwork("airview", 24);
            if (old != null) old.Dispose();
        }
        int w = host.ClientSize.Width, h = host.ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        int head = Px(mini ? 36 : 42);
        header.SetBounds(0, 0, w, head);
        header.Visible = HeaderHeight > 0 || bar.Visible;
        brand.SetBounds(Px(12), (head - Px(24)) / 2, Px(24), Px(24));
        int right = w - Px(4), unit = Px(w < Px(340) ? 31 : 40);
        foreach (string key in new[] { "close", "maximize", "minimize", "pin" }) {
            Button button = buttons[key];
            bool show = key == "close" || right >= unit + Px(133);
            if (show) button.SetBounds(right -= unit, 0, unit, head);
            button.Visible = show;
        }
        int left = brand.Right + Px(8);
        int titleHeight = Math.Min(head, font.Height + Px(3));
        title.SetBounds(left, (head - titleHeight) / 2, Math.Max(0, right - left - Px(4)), titleHeight);

        // Reserve a slot for “more” whenever the volume slider or any action is folded.
        int cell = Px(mini || w < Px(390) ? 34 : 40), pad = Px(7);
        int slots = Math.Max(1, (w - 2 * pad - Px(20)) / cell);
        bool all = slots >= 10;
        string[] priority = { "fullscreen", "mute", "ratio", "mini", "rotate", "hide", "capture", "disconnect" };
        overflow.Clear();
        for (int i = Math.Max(0, slots - 1); i < priority.Length; i++) overflow.Add(priority[i]);
        int x = pad;
        foreach (string key in new[] { "mute", "slider", "ratio", "rotate", "capture", "hide", "mini", "more", "fullscreen", "disconnect" }) {
            bool show = key == "more" ? !all : key == "slider" ? all : !overflow.Contains(key);
            Control item = key == "slider" ? (Control)slider : buttons[key];
            item.Visible = show;
            if (!show) continue;
            int span = key == "slider" ? 2 : 1;
            if (key == "ratio") {
                if (slots >= 12) span = 3;
                item.Text = span == 3 ? " " + ModeNames[mode] : "";
            }
            if (key == "disconnect") {
                if (slots >= 13) span = 2;
                item.Text = span == 2 ? " 断开" : "";
            }
            item.SetBounds(x + Px(1), pad, cell * span - Px(2), cell);
            if (key != "slider") Round(item, Px(8));
            x += cell * span;
        }
        int bw = x + pad, bh = cell + pad * 2;
        bar.SetBounds((w - bw) / 2, Math.Max(0, h - bh - Px(mini ? 10 : 22)), bw, bh);
        Round(bar, Px(15));
        if (toast.Visible) PlaceToast();
        RefreshButtons();
    }

    sealed class MenuColors : ProfessionalColorTable {
        public override Color ToolStripDropDownBackground { get { return PanelColor; } }
        public override Color MenuItemSelected { get { return Hover; } }
        public override Color MenuItemBorder { get { return Hover; } }
        public override Color MenuBorder { get { return Hover; } }
        public override Color ImageMarginGradientBegin { get { return PanelColor; } }
        public override Color ImageMarginGradientMiddle { get { return PanelColor; } }
        public override Color ImageMarginGradientEnd { get { return PanelColor; } }
        public override Color SeparatorDark { get { return Hover; } }
        public override Color SeparatorLight { get { return Hover; } }
    }

    void Option(string name, string action, Image icon, bool selected = false) {
        var item = new ToolStripMenuItem(name, icon, (s,e) => command(action)) {
            Padding = new Padding(Px(4), Px(7), Px(10), Px(7)), TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = selected ? Accent : Color.White
        };
        menu.Items.Add(item);
    }

    void OpenMenu(Button button) {
        if (menu != null) menu.Dispose();
        menu = new ContextMenuStrip { Font = font, ImageScalingSize = new Size(Px(17), Px(17)),
            Renderer = new ToolStripProfessionalRenderer(new MenuColors()) { RoundedEdges = false } };
        menu.Closed += (s,e) => { lastMove = Environment.TickCount; };
        if (button.Name == "ratio" || overflow.Contains("ratio")) {
            for (int i = 0; i < Modes.Length; i++)
                Option(ModeNames[i], Modes[i], i == mode ? Artwork("check", 17) : null, i == mode);
            menu.Items.Add(new ToolStripSeparator());
            Option("手动裁边…", "crop", Artwork("crop", 17));
            Option("放大", "zoomIn", Artwork("add", 17));
            Option("缩小", "zoomOut", Artwork("remove", 17));
            Option("恢复自动适配   Ctrl + 0", "reset", Artwork("refresh", 17));
        }
        if (button.Name == "more") {
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            Option("增大音量   " + volume + "%", "volume:" + Math.Min(100, volume + 10), Artwork("add", 17));
            Option("减小音量", "volume:" + Math.Max(0, volume - 10), Artwork("remove", 17));
            foreach (string action in overflow) {
                if (action == "ratio") continue;
                var b = buttons[action];
                Option(b.AccessibleName, action, b.Image);
            }
        }
        menu.Show(button, new Point(0, -Px(10)), ToolStripDropDownDirection.AboveRight);
    }

    void PlaceToast() {
        int width = Math.Min(Math.Max(1, host.ClientSize.Width - Px(24)), TextRenderer.MeasureText(toast.Text, font).Width + Px(32));
        toast.SetBounds((host.ClientSize.Width - width) / 2, header.Bottom + Px(12), width, Px(36));
        Round(toast, Px(10));
    }

    internal void Notify(string text) {
        if (disposed) return;
        toast.Text = text;
        PlaceToast();
        toastTime = Environment.TickCount;
        toast.Visible = true;
        timer.Start();
    }

    internal void Reveal() {
        if (disposed) return;
        lastMove = Environment.TickCount;
        header.Visible = bar.Visible = true;
        timer.Start();
    }

    void Visibility(object sender, EventArgs e) {
        if (host.Visible) Reveal();
        else {
            if (menu != null) menu.Close();
            timer.Stop();
            toast.Visible = false;
            tips.Hide(host);
        }
    }

    void Tick(object sender, EventArgs e) {
        int now = Environment.TickCount;
        if (Interacting) lastMove = now;
        if (unchecked(now - toastTime) >= 2200) toast.Visible = false;
        if (unchecked(now - lastMove) < 3000) return;
        bar.Visible = false;
        header.Visible = HeaderHeight > 0;
        if (!toast.Visible) timer.Stop();
    }

    public void Dispose() {
        if (disposed) return;
        disposed = true;
        host.VisibleChanged -= Visibility;
        timer.Dispose();
        tips.Dispose();
        if (menu != null) menu.Dispose();
        header.Dispose(); bar.Dispose(); toast.Dispose();
        foreach (Image image in icons.Values) if (image != null) image.Dispose();
        font.Dispose();
    }

    sealed class VolumeSlider : Control {
        internal Action<int> Changed;
        int value;
        bool muted;
        public VolumeSlider() {
            SetStyle(ControlStyles.Selectable, false);
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.Slider;
            TabStop = false;
        }
        internal void Level(int volume, bool muted) {
            if (value == volume && this.muted == muted && AccessibleName != null) return;
            value = volume; this.muted = muted;
            AccessibleName = "投屏音量 " + value + "%";
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e) {
            int r = Height / 8, y = Height / 2, length = Width - r * 3, x = r;
            if (length <= 0) return;
            int at = length * (muted ? 0 : value) / 100;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var track = new Pen(Color.FromArgb(83, 84, 92), Math.Max(2, Height / 12))) {
                g.DrawLine(track, x, y, x + length, y);
                track.Color = Accent;
                g.DrawLine(track, x, y, x + at, y);
            }
            g.FillEllipse(Brushes.White, x + at - r, y - r, r * 2, r * 2);
        }
        void Slide(int x) {
            int r = Height / 8;
            int next = Math.Min(100, Math.Max(0, (x - r) * 100 / Math.Max(1, Width - 3 * r)));
            if (next != value || muted) Changed(next);
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) { Capture = true; Slide(e.X); }
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if (Capture && e.Button == MouseButtons.Left) Slide(e.X);
        }
    }
}
