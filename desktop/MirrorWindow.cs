using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

// One independent top-level window per video session. All presentation and
// session transitions are serialized on the player's Windows message loop.
internal sealed class MirrorWindow : Form
{
    readonly Form player;
    readonly MirrorFrames frames;
    readonly MirrorAnalysis analysis = new MirrorAnalysis();
    readonly MirrorViewport view = new MirrorViewport();
    readonly MirrorChrome chrome;
    readonly Action changed, disconnect;
    readonly Func<int, bool> setVolume;
    readonly Action<string> rememberDisplay;
    readonly Timer pump = new Timer { Interval = 15 };
    readonly Stopwatch clock = Stopwatch.StartNew();
    MirrorCrop crop;
    string device, policy, defaultRatio, display;
    bool ready, automatic, blocked, hold, minimizePlayer, folded, pinned, muted, changing, restoreMax, dragging, saving, closing;
    bool wide, cursorHidden, pendingSample;
    long sampled = -1000, evaluated, proposedAt, lastWide, lastMove, lastMovie;
    double aspect, proposed, opacity;
    int volume = 100, dpi = 96;
    Rectangle portrait, landscape, miniBounds, beforeMaximize;
    Point lastMouse, anchor;
    FormWindowState previousState;
    internal bool Private { get; private set; }
    internal bool Waiting { get; private set; }
    internal bool Fullscreen { get; private set; }
    internal bool Mini { get; private set; }
    internal string Mode { get { return view.Mode; } }
    internal Size ViewSize { get { return view.Size; } }
    int Px(int value) { return (value * dpi + 48) / 96; }
    Rectangle VideoArea { get { return new Rectangle(0, chrome.HeaderHeight, ClientSize.Width, Math.Max(0, ClientSize.Height - chrome.HeaderHeight)); } }

    internal MirrorWindow(Form player, MirrorFrames frames, string device, AirPlayReceiver.Request options,
        Action changed, Action disconnect, Func<int, bool> setVolume, Action<string> rememberDisplay)
    {
        this.player = player; this.frames = frames; this.device = device;
        this.changed = changed; this.disconnect = disconnect;
        this.setVolume = setVolume; this.rememberDisplay = rememberDisplay;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Icon = player.Icon;
        KeyPreview = true;
        DoubleBuffered = ResizeRedraw = true;
        SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        chrome = new MirrorChrome(this, Command);
        Configure(options);
        pump.Tick += Tick;
        pump.Start();
    }

    internal void SetDevice(string value) { device = value; RefreshChrome(); }
    void RefreshChrome() { chrome.UpdateState(device, view.Mode, pinned, volume, muted, view.Angle, view.Zoom); }

    internal void Configure(AirPlayReceiver.Request options)
    {
        string ratio = options.mirrorRatio == "original" || options.mirrorRatio == "fill" ? options.mirrorRatio : "smart";
        string next = options.viewPolicy == "landscape" || options.viewPolicy == "window" ? options.viewPolicy : "smart";
        bool moved = display != options.display;
        display = options.display;
        if (next != policy) blocked = false;
        policy = next;
        hold = options.holdEpisodes != false;
        minimizePlayer = options.mirrorMinimize != false;
        opacity = Math.Max(30, Math.Min(100, options.opacity ?? 100)) / 100.0;
        if (ratio != defaultRatio) { defaultRatio = ratio; view.Select(ratio); }
        RefreshChrome();
        if (!ready) return;
        if (Mini) Opacity = opacity;
        if (moved) {
            portrait = landscape = miniBounds = Rectangle.Empty;
            Place(DesktopOptions.Monitor(player, display));
        }
        if (automatic && policy == "window") Switch(false, false, true);
        FoldPlayer(Fullscreen && minimizePlayer && !Private);
        Follow(clock.ElapsedMilliseconds, true);
        Invalidate(); changed();
    }

    void Tick(object sender, EventArgs e)
    {
        long now = clock.ElapsedMilliseconds;
        if (closing || Private || WindowState == FormWindowState.Minimized) return;
        if (Fullscreen && !cursorHidden && now - lastMove >= 3000 && !dragging && !chrome.Interacting &&
            ContainsFocus && VideoArea.Contains(PointToClient(Cursor.Position))) {
            cursorHidden = true; SetCursor(IntPtr.Zero);
        }
        bool fresh = frames.Read();
        if (fresh) pendingSample = true;
        if (frames.Image == null) {
            if (!Waiting && now >= 4500) { Waiting = true; changed(); }
            return;
        }
        Bitmap image = frames.Image;
        bool resized = image.Size != lastSize;
        bool sample = resized || (pendingSample && now - sampled >= 200);
        if (sample) {
            sampled = now;
            pendingSample = false;
            analysis.Analyze(frames.Pixels, image.Width, image.Height, image.Width * 4, now);
        }
        if (sample || now - evaluated >= 100) {
            evaluated = now;
            Size before = view.Size;
            analysis.Advance(now);
            view.Frame(image.Size, analysis.Region);
            lastSize = image.Size;
            if (!ready) {
                ready = true; Waiting = false;
                aspect = proposed = (double)view.Size.Width / view.Size.Height;
                wide = aspect > 1;
                lastWide = proposedAt = lastMovie = now;
                Place(DesktopOptions.Monitor(player, display));
                Show(); RevealTools();
            } else Follow(now, false);
            if (resized || before != view.Size) { changed(); fresh = true; }
        }
        if (fresh) Invalidate(VideoArea);
    }
    Size lastSize;

    // Geometry and motion are separate signals. A presentation can be wide
    // without being a movie; a movie can fit inside a portrait AirPlay canvas.
    void Follow(long now, bool immediate)
    {
        if (view.Size.IsEmpty || Private || dragging || changing || WindowState == FormWindowState.Minimized ||
            (crop != null && !crop.IsDisposed)) return;
        double ratio = (double)view.Size.Width / view.Size.Height;
        bool horizontal = ratio > 1;
        if (horizontal) lastWide = now;
        if (analysis.Movie) lastMovie = now;
        if ((proposed > 1) != horizontal || Math.Abs(ratio / proposed - 1) > .08) {
            proposed = ratio; proposedAt = now;
        }
        if (!immediate && now - proposedAt < 500) return;
        bool turn = wide != horizontal;
        bool resize = turn || Math.Abs(ratio / aspect - 1) > .1;
        if (resize) {
            Remember();
            wide = horizontal; aspect = ratio;
            if (!turn) {
                if (wide) landscape = Rectangle.Empty; else portrait = Rectangle.Empty;
            }
            if (Mini) miniBounds = Rectangle.Empty;
        }
        if (!wide && now - lastWide >= 750) blocked = false;
        bool manual = view.Angle != 0 || Mode == "manual";
        bool canEnter = wide && !blocked && !Mini && !manual &&
            (policy == "landscape" || (policy == "smart" && analysis.Movie));
        // Pausing a movie and changing orientation are different actions. With
        // episode hold enabled, loss of motion alone cannot shrink a wide player.
        if (automatic && !manual && ((!wide && now - lastWide >= (hold ? 950 : 500)) || policy == "window" ||
            (!hold && policy == "smart" && !analysis.Movie && now - lastMovie > 500))) {
            Switch(false, false, true);
        } else if (!Fullscreen && canEnter) Switch(true, false, true);
        else if (resize && !Fullscreen && WindowState == FormWindowState.Normal) Place(Screen.FromControl(this));
    }

    bool shownWide;
    void Remember()
    {
        if (!ready || changing || Fullscreen || !Visible || WindowState == FormWindowState.Minimized) return;
        if (Mini) miniBounds = Bounds;
        else {
            restoreMax = WindowState == FormWindowState.Maximized;
            var bounds = restoreMax ? (beforeMaximize.IsEmpty ? RestoreBounds : beforeMaximize) : Bounds;
            if (shownWide) landscape = bounds; else portrait = bounds;
        }
    }

    void Place(Screen screen)
    {
        changing = true;
        try {
            var area = screen.WorkingArea;
            WindowState = FormWindowState.Normal;
            beforeMaximize = Rectangle.Empty;
            TopMost = Fullscreen || Mini || pinned;
            Opacity = Mini ? opacity : 1;
            chrome.Arrange(Fullscreen, Mini, dpi);
            if (Fullscreen) Bounds = screen.Bounds;
            else {
                Rectangle target = Mini ? miniBounds : wide ? landscape : portrait;
                if (target.IsEmpty || !area.Contains(target)) {
                    int bar = chrome.HeaderHeight;
                    int maxWidth = Mini ? Math.Min(Px(440), area.Width / 2) : area.Width * 4 / 5;
                    int maxHeight = Mini ? Math.Min(Px(420), area.Height / 2) : area.Height * 9 / 10 - bar;
                    int w = Math.Min(maxWidth, Math.Max(Px(Mini ? 220 : 300), (int)(maxHeight * aspect)));
                    int h = Math.Min(maxHeight, Math.Max(Px(148), (int)(w / aspect))) + bar;
                    int x = Mini ? area.Right - w - Px(24) : area.X + (area.Width - w) / 2;
                    int y = Mini ? area.Bottom - h - Px(24) : area.Y + (area.Height - h) / 2;
                    target = new Rectangle(x, y, w, h);
                }
                Bounds = target;
                shownWide = wide;
                if (!Mini && restoreMax) MaximizePlayer();
            }
            chrome.Arrange(Fullscreen, Mini, dpi);
            Invalidate();
        } finally { changing = false; }
    }

    void MaximizePlayer()
    {
        beforeMaximize = Bounds;
        WindowState = FormWindowState.Maximized;
    }

    void FoldPlayer(bool fold)
    {
        if (player.IsDisposed || player.Disposing) return;
        if (fold && !folded && player.Visible && player.WindowState != FormWindowState.Minimized) {
            previousState = player.WindowState; folded = true;
            player.WindowState = FormWindowState.Minimized;
        } else if (!fold && folded) {
            folded = false;
            if (player.WindowState == FormWindowState.Minimized) player.WindowState = previousState;
        }
    }

    void Switch(bool full, bool mini, bool auto)
    {
        Remember();
        if (!auto && (Fullscreen || mini || Mini)) blocked = true;
        automatic = full && auto;
        Fullscreen = full; Mini = mini;
        Place(Screen.FromControl(this));
        FoldPlayer(full && minimizePlayer);
        if (Visible) Activate();
        RevealTools(); changed();
    }

    internal void Conceal()
    {
        if (Private) return;
        Private = true;
        if (crop != null) crop.Dispose();
        Hide(); RestoreCursor(); FoldPlayer(false);
        if (!player.Visible) player.Show();
        if (player.WindowState == FormWindowState.Minimized) player.WindowState = FormWindowState.Normal;
        player.Activate(); changed();
    }

    internal void RevealVideo()
    {
        if (Private && ready && frames.Read()) {
            var image = frames.Image;
            sampled = clock.ElapsedMilliseconds; pendingSample = false;
            analysis.Analyze(frames.Pixels, image.Width, image.Height, image.Width * 4, sampled);
            view.Frame(image.Size, analysis.Region); lastSize = image.Size;
        }
        Private = false;
        if (ready) {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show(); FoldPlayer(Fullscreen && minimizePlayer); Activate();
            RevealTools(); Invalidate();
        }
        changed();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.Black);
        if (ready && !Private && !closing) view.Paint(e.Graphics, VideoArea, frames);
    }

    Bitmap Snapshot()
    {
        if (!ready || Private || !Visible || WindowState == FormWindowState.Minimized || VideoArea.IsEmpty) return null;
        return view.Snapshot(VideoArea, frames.Image);
    }

    async void SavePicture()
    {
        if (saving) return;
        saving = true;
        try {
            using (Bitmap image = Snapshot()) {
                if (image == null) return;
                string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.Create);
                if (String.IsNullOrEmpty(pictures)) throw new IOException();
                string dir = Path.Combine(pictures, "AirView");
                string name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png";
                await Task.Run(() => {
                    Directory.CreateDirectory(dir);
                    using (var output = new FileStream(Path.Combine(dir, name), FileMode.CreateNew, FileAccess.Write))
                        image.Save(output, ImageFormat.Png);
                });
            }
            chrome.Notify(@"截图已保存到 图片\AirView");
        } catch (Exception) { chrome.Notify("截图保存失败，请检查图片文件夹"); }
        finally { saving = false; }
    }

    void AdjustVolume(int level, bool mute)
    {
        level = Math.Max(0, Math.Min(100, level));
        if (!setVolume(mute ? 0 : level)) { chrome.Notify("音量调整失败"); return; }
        volume = level; muted = mute;
        RefreshChrome();
        chrome.Notify(muted ? "镜像已静音" : "镜像音量  " + volume + "%");
    }

    void AdjustView()
    {
        RefreshChrome();
        Follow(clock.ElapsedMilliseconds, true);
        Invalidate(); changed();
    }

    void Command(string command)
    {
        if (closing || Private) return;
        RevealTools();
        switch (command) {
            case "disconnect":
                closing = true;
                BeginInvoke(new Action(() => { if (!IsDisposed) disconnect(); })); return;
            case "hide": Conceal(); return;
            case "drag":
                if (!Fullscreen) { ReleaseCapture(); PostMessage(Handle, 0xa1, (IntPtr)2, IntPtr.Zero); }
                return;
            case "minimize": WindowState = FormWindowState.Minimized; return;
            case "maximize":
                if (WindowState == FormWindowState.Maximized) {
                    WindowState = FormWindowState.Normal;
                    // RestoreBounds includes the non-client frame we removed.
                    if (!beforeMaximize.IsEmpty) Bounds = beforeMaximize;
                    beforeMaximize = Rectangle.Empty;
                } else MaximizePlayer();
                RefreshChrome(); return;
            case "pin":
                pinned = !pinned; TopMost = pinned || Mini || Fullscreen; RefreshChrome();
                chrome.Notify(pinned ? "已开启窗口置顶" : "已取消窗口置顶"); return;
            case "fullscreen": Switch(!Fullscreen, false, false); return;
            case "mini": Switch(false, !Mini, false); return;
            case "mute": AdjustVolume(volume, !muted); return;
            case "capture": SavePicture(); return;
            case "rotate": view.Rotate(); chrome.Notify("旋转  " + view.Angle + "°"); break;
            case "smart": case "original": case "fill": case "manual": case "reset":
                if (command == "reset") blocked = false;
                view.Select(command); break;
            case "zoomIn": case "zoomOut":
                view.Scale(command == "zoomIn" ? 10 : -10); chrome.Notify("缩放  " + view.Zoom + "%"); break;
            case "crop":
                if (crop != null && !crop.IsDisposed) { crop.Activate(); return; }
                crop = new MirrorCrop(view.CurrentCrop(), value => {
                    crop = null; view.SetCrop(value); AdjustView();
                });
                crop.Show(this); return;
            default:
                if (command.StartsWith("volume:", StringComparison.Ordinal)) {
                    int value;
                    if (Int32.TryParse(command.Substring(7), out value)) AdjustVolume(value, false);
                }
                return;
        }
        AdjustView();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        switch (key) {
            case Keys.F: case Keys.Alt | Keys.Enter: Command("fullscreen"); break;
            case Keys.Escape:
                if (Fullscreen) Command("fullscreen");
                else if (Mini) Command("mini");
                else return base.ProcessCmdKey(ref msg, key);
                break;
            case Keys.P: Command("mini"); break;
            case Keys.M: Command("mute"); break;
            case Keys.T: Command("pin"); break;
            case Keys.R: Command("rotate"); break;
            case Keys.Control | Keys.S: Command("capture"); break;
            case Keys.Control | Keys.H: Command("hide"); break;
            case Keys.Control | Keys.D0: case Keys.Control | Keys.NumPad0: Command("reset"); break;
            default: return base.ProcessCmdKey(ref msg, key);
        }
        return true;
    }

    void RestoreCursor()
    {
        if (!cursorHidden) return;
        cursorHidden = false;
        SetCursor(Cursors.Default.Handle);
    }

    void RevealTools()
    {
        lastMove = clock.ElapsedMilliseconds;
        RestoreCursor(); chrome.Reveal();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        RevealTools();
        if (e.Button != MouseButtons.Left) return;
        if (e.Clicks == 2) { Command("fullscreen"); return; }
        if (Mode == "manual" && view.Zoom > 100) {
            dragging = Capture = true; anchor = e.Location;
        } else if (Mini) Command("drag");
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) dragging = false;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (lastMouse == e.Location) return;
        lastMouse = e.Location;
        RevealTools();
        if (dragging && e.Button == MouseButtons.Left) {
            view.Pan(e.X - anchor.X, e.Y - anchor.Y); anchor = e.Location; Invalidate(VideoArea);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (e.Delta == 0) return;
        RevealTools();
        if ((ModifierKeys & Keys.Control) != 0) Command(e.Delta > 0 ? "zoomIn" : "zoomOut");
        else AdjustVolume(volume + Math.Sign(e.Delta) * 5, false);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (chrome == null || changing || closing) return;
        if (WindowState == FormWindowState.Minimized) { RestoreCursor(); FoldPlayer(false); return; }
        chrome.Arrange(Fullscreen, Mini, dpi);
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        if (changing || closing || Fullscreen) return;
        Remember();
        var screen = Screen.FromControl(this);
        if (screen.DeviceName == DesktopOptions.Monitor(player, display).DeviceName) return;
        display = DesktopOptions.DisplayName(screen);
        rememberDisplay(display);
    }

    [DllImport("user32")] static extern int GetDpiForWindow(IntPtr window);
    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("user32")] static extern bool PostMessage(IntPtr window, int message, IntPtr wp, IntPtr lp);
    [DllImport("user32")] static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr window, out NativeRect bounds);
    [DllImport("user32")] static extern bool GetUpdateRect(IntPtr window, out NativeRect bounds, bool erase);
    [DllImport("user32")] static extern bool IsZoomed(IntPtr window);
    [DllImport("user32")] static extern IntPtr GetWindowDC(IntPtr window);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("user32")] static extern int FillRect(IntPtr dc, ref NativeRect bounds, IntPtr brush);
    [DllImport("gdi32")] static extern IntPtr GetStockObject(int id);
    [DllImport("gdi32")] static extern int ExcludeClipRect(IntPtr dc, int left, int top, int right, int bottom);
    [StructLayout(LayoutKind.Sequential)] struct MinMaxInfo { public Point Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }

    protected override CreateParams CreateParams {
        get {
            var p = base.CreateParams;
            p.Style |= 0x000f0000; // sizing border, system menu, minimize and maximize
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        dpi = GetDpiForWindow(Handle);
        frameSize = Size.Empty;
        int dark = 1, noBorder = -2; // DWMWA_COLOR_NONE
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        DwmSetWindowAttribute(Handle, 34, ref noBorder, sizeof(int));
        if (chrome != null) chrome.Arrange(Fullscreen, Mini, dpi);
    }

    // WM_NCPAINT precedes WM_SIZE: ClientSize may still describe the last
    // frame. Back the exposed area before Windows displays its default brush.
    // After first show, respect child clipping and never erase a steady frame.
    Size frameSize;
    void PrepareFrame(IntPtr window)
    {
        NativeRect client, dirty;
        if (!GetClientRect(window, out client) || client.Right <= 0 || client.Bottom <= 0 ||
            (frameSize.Width == client.Right && frameSize.Height == client.Bottom) ||
            !GetUpdateRect(window, out dirty, false)) return;
        IntPtr dc = frameSize.IsEmpty ? GetWindowDC(window) : GetDC(window);
        if (dc == IntPtr.Zero) return;
        try {
            // A bounding rectangle for two exposed strips can span the entire
            // video. Keep its existing pixels until the double-buffered paint.
            Size previous = !beforeMaximize.IsEmpty && !IsZoomed(window) ? beforeMaximize.Size : frameSize;
            if (!previous.IsEmpty && dirty.Left == 0 && dirty.Top == 0 &&
                dirty.Right == client.Right && dirty.Bottom == client.Bottom)
                ExcludeClipRect(dc, 0, 0, previous.Width, previous.Height);
            FillRect(dc, ref dirty, GetStockObject(4)); // BLACK_BRUSH
            frameSize = new Size(client.Right, client.Bottom);
        } finally { ReleaseDC(window, dc); }
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg) {
            case 0x83: m.Result = IntPtr.Zero; return; // WM_NCCALCSIZE
            case 0x85: // WM_NCPAINT: the entire window is our client area.
                PrepareFrame(m.HWnd); m.Result = IntPtr.Zero; return;
            case 0x86: // WM_NCACTIVATE: change activation without painting a native frame.
                m.LParam = new IntPtr(-1); break;
            case 0x20: // Never hide the cursor for another application.
                if (cursorHidden && (m.LParam.ToInt64() & 0xffff) == 1) {
                    SetCursor(IntPtr.Zero); m.Result = (IntPtr)1; return;
                }
                break;
            case 0x84: // WM_NCHITTEST
                if (!Fullscreen && WindowState == FormWindowState.Normal) {
                    var p = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
                    int edge = Px(6), corner = Px(14);
                    bool left = p.X < corner, right = p.X >= ClientSize.Width - corner;
                    bool top = p.Y < corner, bottom = p.Y >= ClientSize.Height - corner;
                    if (p.X < edge || p.X >= ClientSize.Width - edge || p.Y < edge || p.Y >= ClientSize.Height - edge) {
                        m.Result = (IntPtr)(top ? (left ? 13 : right ? 14 : 12) : bottom ? (left ? 16 : right ? 17 : 15) : left ? 10 : 11);
                        return;
                    }
                }
                break;
            case 0x24: // WM_GETMINMAXINFO
                base.WndProc(ref m);
                var info = (MinMaxInfo)Marshal.PtrToStructure(m.LParam, typeof(MinMaxInfo));
                Screen screen = Screen.FromHandle(m.HWnd);
                var area = Fullscreen ? screen.Bounds : screen.WorkingArea;
                info.MaxPosition = new Point(area.Left - screen.Bounds.Left, area.Top - screen.Bounds.Top);
                info.MaxSize = new Point(area.Width, area.Height);
                info.MinTrack = new Point(Math.Min(area.Width, Px(Mini ? 200 : 264)), Math.Min(area.Height, Px(Mini ? 132 : 186)));
                Marshal.StructureToPtr(info, m.LParam, false); return;
            case 0x2e0: // WM_DPICHANGED
                dpi = m.WParam.ToInt32() & 0xffff;
                var r = (NativeRect)Marshal.PtrToStructure(m.LParam, typeof(NativeRect));
                var suggested = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                Bounds = Fullscreen ? Screen.FromRectangle(suggested).Bounds : suggested;
                if (chrome != null) chrome.Arrange(Fullscreen, Mini, dpi);
                return;
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Command("disconnect"); }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed) {
            closing = true;
            pump.Dispose(); RestoreCursor();
            if (crop != null) crop.Dispose();
            chrome.Dispose(); analysis.Reset(); FoldPlayer(false);
        }
        base.Dispose(disposing);
    }
}
