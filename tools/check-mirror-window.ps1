param([string]$Exe = (Join-Path $PSScriptRoot '..\dist\AirView.exe'))

# Run in a disposable Windows PowerShell host: powershell.exe -NoProfile -STA -File tools/check-mirror-window.ps1
# No network, receiver process, screen capture, user media or interactive desktop is required.
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $Exe).Path
Add-Type -ReferencedAssemblies System.Windows.Forms,System.Drawing,System.Web.Extensions -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

public sealed class MirrorWindowCheck {
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError=true)] static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    static volatile string stage = "desktop";

    public static void Run(string path) {
        IntPtr desktop = CreateDesktop("AirViewMovieTest" + Guid.NewGuid().ToString("N"), IntPtr.Zero, IntPtr.Zero,
            0, 0x0001 | 0x0002 | 0x0040 | 0x0080, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            var done = new TaskCompletionSource<Exception>();
            var worker = new Thread(() => {
                try {
                    if (!SetThreadDesktop(desktop)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (SetThreadDpiAwarenessContext(new IntPtr(-4)) == IntPtr.Zero)
                        throw new InvalidOperationException("Cannot enable PerMonitorV2");
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, true);
                    try { new MirrorWindowCheck().Exercise(path); }
                    finally { Application.ExitThread(); }
                    done.SetResult(null);
                } catch (Exception error) { done.SetResult(error.GetBaseException()); }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.IsBackground = true;
            worker.Start();
            if (!done.Task.Wait(45000)) throw new TimeoutException("Mirror test timed out at " + stage);
            if (done.Task.Result != null) throw done.Task.Result;
        } finally { CloseDesktop(desktop); }
    }

    const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    const string Device = "Test iPhone";
    const int W = 360, H = 780;
    readonly int[] pixels = new int[W * H];
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly string client = "CLIENT " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Device));
    int sequence;
    Form player;
    object receiver;
    MemoryMappedViewAccessor writer;
    public sealed class Status { public bool video, privacy, fullscreen, mini; public string state; public int viewWidth, viewHeight; }
    public sealed class Envelope { public Status value; }
    Status status;

    FieldInfo Field(string name) { return receiver.GetType().GetField(name, Flags); }
    void Send(string line) {
        stage = line.Split(' ')[0];
        receiver.GetType().GetMethod("Event", Flags).Invoke(receiver, new object[] { "AIRVIEW " + line });
    }
    void Handle(object request) {
        receiver.GetType().GetMethod("Handle", Flags).Invoke(receiver, new object[] { json.Serialize(request) });
    }
    void Layout(string policy) {
        Handle(new { action="layout", viewPolicy=policy, mirrorRatio="smart", mirrorMinimize=true, holdEpisodes=true, opacity=100 });
    }
    void Command(string command) {
        stage = command;
        player.GetType().GetMethod("Command", Flags).Invoke(player, new object[] { command });
        Application.DoEvents();
    }
    void Check(bool ok, string message) {
        if (!ok) throw new InvalidOperationException(stage + ": " + message +
            (player == null || player.IsDisposed ? "" : ", window=" + player.Bounds + ", screen=" + Screen.FromControl(player).Bounds));
    }
    bool Full { get { return player.Bounds == Screen.FromControl(player).Bounds; } }
    bool Visible { get { return player.Visible && IsWindowVisible(player.Handle); } }
    void Escape() {
        stage = "Esc";
        var message = Message.Create(player.Handle, 0x100, (IntPtr)Keys.Escape, IntPtr.Zero);
        bool handled = (bool)player.GetType().GetMethod("ProcessCmdKey", Flags).Invoke(player, new object[] { message, Keys.Escape });
        Application.DoEvents();
        Check(handled && !Full && !status.fullscreen, "Esc did not exit full screen");
    }
    void CheckColors(Bitmap image, bool rotated) {
        int w = image.Width, h = image.Height;
        Color top = rotated ? image.GetPixel(w * 3/4, h/2) : image.GetPixel(w/2, h/4);
        Color bottom = rotated ? image.GetPixel(w/4, h/2) : image.GetPixel(w/2, h * 3/4);
        Check(top.R > top.B + 100 && bottom.B > bottom.R + 100, "Inverted or missing BGRA image");
    }
    Size Snapshot(bool landscape, bool rotated = false) {
        using (var image = (Bitmap)player.GetType().GetMethod("Snapshot", Flags).Invoke(player, null)) {
            Check(image != null && (image.Width > image.Height) == landscape, "Wrong snapshot orientation");
            CheckColors(image, rotated);
            return image.Size;
        }
    }
    int CheckPaint(bool verifyColors = true) {
        using (var image = new Bitmap(player.ClientSize.Width, player.ClientSize.Height))
        using (var graphics = Graphics.FromImage(image))
        using (var args = new PaintEventArgs(graphics, player.ClientRectangle)) {
            player.GetType().GetMethod("OnPaint", Flags).Invoke(player, new object[] { args });
            if (verifyColors) CheckColors(image, false);
            // Count the movie itself on a scanline through its red half. Neither
            // the black bars nor the neutral player controls are part of it.
            int width = 0;
            for (int x = 0; x < image.Width; ++x) {
                Color c = image.GetPixel(x, image.Height * 9 / 20);
                if (c.R > c.B + 100) ++width;
            }
            return width;
        }
    }

    // The next client repaint covers a transient Windows border. Sample just
    // after each non-client message, and only on our isolated synthetic player.
    sealed class BorderProbe : NativeWindow {
        [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr window);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int left, top, right, bottom; }
        const int Paint = 0x85, Activate = 0x86;
        public int paints, activations;
        public string flash;

        void Sample(IntPtr dc, int x, int y, int msg) {
            uint pixel = GetPixel(dc, x, y);
            if (pixel == 0xffffffff) return; // CLR_INVALID, not white
            if (msg == Paint) ++paints; else ++activations;
            if (flash == null && (pixel & 255) > 215 && ((pixel >> 8) & 255) > 215 && ((pixel >> 16) & 255) > 215)
                flash = String.Format("Bright edge {0:x6} at ({1}, {2}) after {3}", pixel, x, y,
                    msg == Paint ? "WM_NCPAINT" : "WM_NCACTIVATE");
        }
        protected override void WndProc(ref Message m) {
            base.WndProc(ref m);
            Rect rect;
            if ((m.Msg != Paint && m.Msg != Activate) || Handle == IntPtr.Zero || !GetWindowRect(Handle, out rect)) return;
            int w = rect.right - rect.left, h = rect.bottom - rect.top;
            IntPtr dc = GetWindowDC(Handle);
            if (dc == IntPtr.Zero) return;
            try {
                for (int i = 0; i < 3; ++i) {
                    Sample(dc, i, h / 2, m.Msg); Sample(dc, w - i - 1, h / 2, m.Msg);
                    Sample(dc, w / 2, i, m.Msg); Sample(dc, w / 2, h - i - 1, m.Msg);
                }
            } finally { ReleaseDC(Handle, dc); }
        }
    }
    void CheckBorder(Form owner) {
        stage = "focus and resize";
        Rectangle original = player.Bounds;
        var probe = new BorderProbe();
        probe.AssignHandle(player.Handle);
        try {
            owner.Activate(); Application.DoEvents();
            player.Activate(); Application.DoEvents();
            player.Size = new Size(original.Width + 48, original.Height + 16); Application.DoEvents();
            player.Bounds = original; Application.DoEvents();
            Command("maximize");
            Check(player.WindowState == FormWindowState.Maximized, "Maximize did not take effect");
            Command("maximize");
            Check(player.Bounds == original, "Native frame changed the original size on restore: " + original);
        } finally { probe.ReleaseHandle(); }
        Check(probe.activations > 0 && probe.paints > 0, "No readable window-edge pixels during focus or resize");
        Check(probe.flash == null, probe.flash);
    }

    enum Feed { Portrait, Landscape, Film, WideFilm }
    void Frame(Feed feed, bool controls = false) {
        int w = feed == Feed.Landscape || feed == Feed.WideFilm ? H : W, h = pixels.Length / w;
        // A movie with horizontal bars in portrait, or vertical bars on a wide phone.
        int top = feed == Feed.Film ? 300 : 0, end = h - top;
        int left = feed == Feed.WideFilm ? 90 : 0;
        int level = top > 0 || left > 0 ? 55 + ((sequence / 2 * 19) % 173) : 122;
        int red = unchecked((int)0xffe00010) | (level << 8);
        int blue = unchecked((int)0xff1000e0) | (level << 8);
        if (top > 0 || left > 0) Array.Clear(pixels, 0, pixels.Length);
        for (int y = top; y < end; ++y)
            for (int x = left; x < w - left; ++x) pixels[y * w + x] = y < h / 2 ? red : blue;
        if (controls) {
            // The film does not change size when the phone shows its title and seek bar.
            for (int y = 28; y < 40; ++y) for (int x = 12; x < 108; ++x) pixels[y * w + x] = 0xeeeeee;
            for (int y = h - 36; y < h - 30; ++y) for (int x = 12; x < w - 12; ++x) pixels[y * w + x] = 0xeeeeee;
        }
        writer.Write(0, ++sequence);
        Thread.MemoryBarrier();
        writer.Write(4, w); writer.Write(8, h); writer.Write(12, w * 4);
        Marshal.Copy(pixels, 0, IntPtr.Add(writer.SafeMemoryMappedViewHandle.DangerousGetHandle(), 64), pixels.Length);
        Thread.MemoryBarrier();
        writer.Write(0, ++sequence);
    }
    void Play(Feed feed, int milliseconds, bool forbidFull = false) {
        stage = feed.ToString();
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < milliseconds) {
            Frame(feed);
            Application.DoEvents();
            if (forbidFull) Check(!Full, "Unexpected automatic full screen");
            Thread.Sleep(40);
        }
        Application.DoEvents();
    }

    string unstable;
    void CheckOverlays(Feed feed) {
        stage = feed + " playback controls";
        Rectangle bounds = player.Bounds;
        Size settled = new Size(status.viewWidth, status.viewHeight), last = settled;
        int width = CheckPaint(), minimum = width, maximum = width;
        Check(width > 0, "No film rendered before the overlay");
        string changes = settled.ToString();
        bool moved = false, resized = false;
        foreach (bool controls in new[] { true, false }) {
            var clock = Stopwatch.StartNew();
            long nextProbe = 0;
            do {
                Frame(feed, controls);
                Application.DoEvents();
                moved |= !Visible || !Full || !status.fullscreen || player.Bounds != bounds;
                Size current = new Size(status.viewWidth, status.viewHeight);
                if (current != last || clock.ElapsedMilliseconds >= nextProbe) {
                    int actual = CheckPaint(false);
                    minimum = Math.Min(minimum, actual); maximum = Math.Max(maximum, actual);
                    nextProbe = clock.ElapsedMilliseconds + 300;
                }
                if (current != last) {
                    last = current;
                    changes += " -> " + current;
                    resized |= Math.Abs(current.Height - settled.Height) > settled.Height / 20 ||
                               Math.Abs(current.Width - settled.Width) > settled.Width / 20;
                }
                Thread.Sleep(40);
            } while (clock.ElapsedMilliseconds < (controls ? 2100 : 2500));
        }
        if (moved || resized || maximum - minimum > width / 20)
            unstable += feed + ": " + changes + ", rendered width=" + minimum + ".." + maximum + ", left full screen=" + moved + ". ";
    }
    // A phone can stop sending frames as soon as a static page has rotated.
    // Pump the real UI timers without writing a duplicate frame to nudge them.
    void SingleFrame(Feed feed, bool expectFull) {
        stage = "single " + feed.ToString();
        Frame(feed);
        var clock = Stopwatch.StartNew();
        do {
            Application.DoEvents();
            if (expectFull && clock.ElapsedMilliseconds < 350) Check(!Full, "Rotation debounce was skipped");
            if (Visible && Full == expectFull && status.fullscreen == expectFull &&
                (status.viewWidth > status.viewHeight) == (feed == Feed.Landscape) &&
                (expectFull || player.Width < player.Height)) return;
            Thread.Sleep(15);
        } while (clock.ElapsedMilliseconds < 1800);
        Check(false, "Window needed another frame to complete orientation change");
    }
    void NoImage(object frames, string reason) {
        var image = frames.GetType().GetProperty("Image", Flags);
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 250) {
            Application.DoEvents();
            Check(image.GetValue(frames, null) == null, reason);
            Thread.Sleep(20);
        }
    }

    void Exercise(string path) {
        stage = "fixture";
        var app = Assembly.LoadFrom(path);
        using (var owner = new Form()) {
            owner.ShowInTaskbar = false;
            owner.Show();
            Action<string> publish = message => {
                if (message.Contains("\"type\":\"airplay\"")) status = json.Deserialize<Envelope>(message).value;
            };
            receiver = Activator.CreateInstance(app.GetType("AirPlayReceiver", true), owner, publish);
            try {
                Field("state").SetValue(receiver, "starting");
                Field("name").SetValue(receiver, "AirView test");
                var frames = Activator.CreateInstance(app.GetType("MirrorFrames", true), true);
                Field("frames").SetValue(receiver, frames);
                string name = (string)frames.GetType().GetField("Name", Flags).GetValue(frames);
                using (var map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite))
                using (writer = map.CreateViewAccessor()) {
                    Layout("smart");
                    Send("READY"); Send(client); Send("VIDEO");
                    player = (Form)Field("mirror").GetValue(receiver);
                    Check(player != null, "No mirror created");
                    writer.Write(0, ++sequence);
                    writer.Write(4, H); writer.Write(8, W); writer.Write(12, H * 4);
                    NoImage(frames, "Reader accepted a frame being written");
                    writer.Write(8, 0); writer.Write(0, ++sequence);
                    NoImage(frames, "Reader accepted a frame with zero height");
                    Play(Feed.Portrait, 1000, true);
                    Check(Visible && player.FormBorderStyle == FormBorderStyle.None, "Missing borderless player");
                    Check(player.Text == "AirView \u60a6\u6295 \u00b7 " + Device, "Unexpected Windows title: " + player.Text);
                    Check(player.Width < player.Height && Screen.FromControl(player).WorkingArea.Contains(player.Bounds), "Invalid portrait layout");
                    Check(status.video && status.viewWidth == W && status.viewHeight == H, "Wrong view size sent to host");
                    Snapshot(false); CheckPaint();
                    CheckBorder(owner);
                    Rectangle original = player.Bounds;
                    Layout("landscape");
                    SingleFrame(Feed.Landscape, true);
                    SingleFrame(Feed.Portrait, false);
                    Check(player.Bounds == original && owner.WindowState == FormWindowState.Normal,
                        "Single portrait frame did not restore the previous window and host");
                    Layout("window");
                    Play(Feed.Film, 2800, true);
                    Check(player.Width > player.Height && !status.fullscreen, "Window-only mode ignored the active movie aspect");
                    Play(Feed.Portrait, 1800, true);
                    Check(player.Width < player.Height, "Window-only mode did not return to portrait");
                    Layout("smart");
                    Play(Feed.Landscape, 1800, true);
                    Check(player.Width > player.Height, "Static landscape did not resize the window");
                    Play(Feed.Portrait, 1500, true);
                    Check(player.Width < player.Height, "Did not restore portrait layout");
                    Play(Feed.Film, 3200);
                    Check(Full && status.fullscreen && status.viewWidth > status.viewHeight, "Moving movie in portrait did not enter full screen");
                    Check(owner.WindowState == FormWindowState.Minimized, "Host remained open in full screen");
                    Snapshot(true); CheckPaint();
                    CheckOverlays(Feed.Film);
                    Play(Feed.Portrait, 2700);
                    Check(!Full && !status.fullscreen && player.Width < player.Height && owner.WindowState == FormWindowState.Normal,
                        "Portrait did not automatically return to a window");
                    Play(Feed.WideFilm, 3000);
                    Check(Full && status.fullscreen && status.viewWidth < H, "Native landscape movie did not settle");
                    CheckOverlays(Feed.WideFilm);
                    Play(Feed.Portrait, 2200);
                    Check(!Full && player.Bounds == original && owner.WindowState == FormWindowState.Normal,
                        "Original portrait window not restored after native landscape movie");
                    Check(unstable == null, "Transient phone controls disturbed playback: " + unstable);
                    Play(Feed.Film, 3200);
                    Check(Full, "A later movie did not resume automatic full screen");
                    Escape();
                    Check(owner.WindowState == FormWindowState.Normal, "Esc did not restore the host");
                    Play(Feed.Film, 1900, true);
                    Play(Feed.Portrait, 1800, true);
                    Check(player.Width < player.Height, "Portrait layout not restored after film");
                    Size normal = player.Size;
                    Command("mini");
                    Check(Visible && status.mini && player.TopMost && player.Height < normal.Height, "Mini player did not shrink or float");
                    Command("mini");
                    Check(!status.mini && !player.TopMost && player.Size == normal, "Mini player did not restore window");
                    Command("pin"); Check(player.TopMost, "Pin did not take effect");
                    Command("pin"); Check(!player.TopMost, "Unpin did not take effect");
                    Command("rotate"); Snapshot(true, true);
                    Command("reset");
                    Size whole = Snapshot(false);
                    Command("zoomIn");
                    Size zoomed = Snapshot(false);
                    Check(zoomed.Height < whole.Height || zoomed.Width < whole.Width, "Zoom did not change visible pixels");
                    Command("original"); Check(Snapshot(false) == whole, "Original ratio retained zoom");
                    Command("hide");
                    Check(!Visible && status.privacy && status.video, "Privacy did not hide the live mirror");
                    Check(player.GetType().GetMethod("Snapshot", Flags).Invoke(player, null) == null, "Privacy still allowed snapshots");
                    Handle(new { action="show" });
                    Play(Feed.Portrait, 300, true);
                    Check(Visible && !status.privacy, "Could not reopen hidden player");
                    Send("IDLE"); Application.DoEvents();
                    Check(player.IsDisposed && Field("mirror").GetValue(receiver) == null && !status.video && status.state == "ready",
                        "IDLE did not release the player");
                    NoImage(frames, "Previous phone image retained");
                    Layout("landscape");
                    Send(client); Send("VIDEO");
                    player = (Form)Field("mirror").GetValue(receiver);
                    NoImage(frames, "Reconnection redisplayed the preceding session");
                    SingleFrame(Feed.Landscape, true);
                    SingleFrame(Feed.Portrait, false);
                    Send("IDLE");
                }
            } finally { ((IDisposable)receiver).Dispose(); }
        }
    }
}
'@
[MirrorWindowCheck]::Run($path)
Write-Output 'Mirror window OK: frame integrity, branding, focus and resize edges, single-frame rotation, all three layout policies, stable embedded and native movies during phone controls, auto full screen, Esc, mini, pin, rotation, zoom, snapshots, privacy, IDLE and reconnect.'
