using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: AssemblyTitle(AirView.ProductTitle)]
[assembly: AssemblyProduct(AirView.ProductTitle)]
[assembly: AssemblyDescription("悦投 · 家庭影音中心")]

internal sealed class AirView : Form
{
    internal const string ProductTitle = "AirView 悦投";
    internal const string ReceiverFile = ProductTitle + ".exe";
    const string Host = "airview.local";
    const int WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84, WM_GETMINMAXINFO = 0x24;
    const int WM_DPICHANGED = 0x2e0, WM_NCLBUTTONDOWN = 0xa1, HTCAPTION = 2;
    const int WS_THICKFRAME = 0x40000, WS_SYSMENU = 0x80000, WS_MINIMIZEBOX = 0x20000, WS_MAXIMIZEBOX = 0x10000;
    const int WS_EX_NOACTIVATE = 0x08000000, DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("user32")] static extern int GetDpiForWindow(IntPtr window);
    [DllImport("user32")] static extern int GetDpiForSystem();
    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("user32")] static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    struct MinMaxInfo { public Point Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }

    readonly WebView2 view = new WebView2();
    readonly AirPlayReceiver receiver;
    readonly AndroidReceiver android;
    readonly UsbMirror usb;
    readonly MediaLibrary library;
    readonly DesktopOptions desktop;
    readonly PhoneHub phone;
    readonly DlnaReceiver dlna;
    readonly UpdateClient updates;
    readonly UsageStats usage;
    string readyEvent;
    bool closing;
    bool receiveOnLaunch;
    readonly string shot, route;
    int dpi = GetDpiForSystem();
    bool mini, fullscreen, loaded, restoreMaximized, restorePinned, changingMode;
    double miniOpacity=1;
    Rectangle restoreBounds, normalBounds;
    string previousState;

    [STAThread]
    static int Main(string[] args)
    {
        if ((args.Length == 2 || args.Length == 3) && args[0] == "--allow-lan")
            return args[1] == AirPlayReceiver.HomeAddress() ? LanFirewall.Configure(args[1], args.Length == 3 ? args[2] : "airplay") : 2;
        bool capture = args.Length >= 2 && args[0] == "--screenshot";
        if (capture && !Path.IsPathRooted(args[1])) return 2;
        // The inbox csc targets legacy Framework defaults. Opt into the OS
        // TLS policy before the first HTTPS request (updates and USB tools).
        AppContext.SetSwitch("Switch.System.Net.DontEnableSystemDefaultTlsVersions", false);
        AppContext.SetSwitch("Switch.System.Net.DontEnableSchUseStrongCrypto", false);
        Application.EnableVisualStyles();
        System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.SystemDefault;
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new AirView(capture ? args[1] : null,
            capture && args.Length > 2 && args[2].StartsWith("#") ? args[2] : "", Array.IndexOf(args,"--receive") >= 0,
            !capture && UsageStats.Available(AppDomain.CurrentDomain.BaseDirectory, args)));
        return Environment.ExitCode;
    }

    AirView(string screenshot, string hash, bool receive, bool allowUsage)
    {
        shot = screenshot;
        route = hash;
        receiveOnLaunch = receive;
        receiver = new AirPlayReceiver(this, Publish);
        usb = new UsbMirror(this, Publish);
        android = new AndroidReceiver(this, Publish, receiver.AndroidPlaying, () => receiver.Connected || usb.Active);
        Text = ProductTitle;
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(17, 18, 21);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        if (shot != null) { Opacity = 0; ShowInTaskbar = false; }
        Rectangle area = Screen.PrimaryScreen.WorkingArea;
        int width = Math.Min(Px(1380), area.Width), height = Math.Min(Px(888), area.Height);
        Bounds = new Rectangle(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
        view.Dock = DockStyle.Fill;
        view.DefaultBackgroundColor = BackColor;
        view.AllowExternalDrop = false;
        Controls.Add(view);
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AirView", shot == null ? "Library" : "PreviewLibrary");
        desktop = new DesktopOptions(this, Publish, directory, shot != null);
        library = new MediaLibrary(this, Publish, directory);
        phone = new PhoneHub(this, Publish);
        dlna = new DlnaReceiver(this, Publish);
        readyEvent = Environment.GetEnvironmentVariable("AIRVIEW_UPDATE_READY");
        Environment.SetEnvironmentVariable("AIRVIEW_UPDATE_READY", null);
        updates = new UpdateClient(Path.Combine(Path.GetDirectoryName(directory), "Updates"), shot != null,
            Publish, () => !receiver.Stopped, desktop.ExitForUpdate);
        if (allowUsage) usage = new UsageStats(Path.GetDirectoryName(directory), Publish);
        FormClosing += (s,e) => {
            Rectangle regular = mini || fullscreen ? restoreBounds : WindowState == FormWindowState.Normal ? Bounds : !normalBounds.IsEmpty ? normalBounds : RestoreBounds;
            if (!desktop.Closing(e, regular)) return;
            closing = true;
            if (usage != null) usage.Dispose();
            updates.Dispose(); android.Dispose(); usb.Dispose(); receiver.Dispose(); phone.Dispose(); dlna.Dispose(); library.Dispose(); desktop.Dispose();
        };
    }

    void Publish(string message)
    {
        if (closing || IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) {
            try { BeginInvoke(new Action<string>(Publish), message); } catch (InvalidOperationException) { }
            return;
        }
        if (view.CoreWebView2 != null) view.CoreWebView2.PostWebMessageAsJson(message);
    }

    int Px(int value) { return (value * dpi + 48) / 96; }
    protected override bool ShowWithoutActivation { get { return shot != null; } }
    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams p = base.CreateParams;
            p.Style |= WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU;
            if (shot != null) p.ExStyle |= WS_EX_NOACTIVATE;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        dpi = GetDpiForWindow(Handle);
        int dark = 1;
        DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        UpdateBorder();
    }

    void UpdateBorder()
    {
        // Leave a narrow native hit area outside the WebView child HWND.
        Padding = new Padding(!fullscreen && WindowState == FormWindowState.Normal ? Px(5) : 0);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            if (!File.Exists(Path.Combine(root, "index.html"))) throw new FileNotFoundException("找不到 index.html，请完整解压应用文件夹。");
            string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AirView", shot == null ? "WebView2" : "Preview");
            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var environment = await CoreWebView2Environment.CreateAsync(null, profile, options);
            if (IsDisposed) return;
            await view.EnsureCoreWebView2Async(environment);
            if (IsDisposed) return;
            var browser = view.CoreWebView2;
            var settings = browser.Settings;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.AreHostObjectsAllowed = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsPinchZoomEnabled = false;
            settings.IsSwipeNavigationEnabled = false;
            browser.SetVirtualHostNameToFolderMapping(Host, root, CoreWebView2HostResourceAccessKind.Deny);
            library.Attach(browser);
            dlna.Attach(browser);
            browser.NewWindowRequested += (s, request) => request.Handled = true;
            browser.NavigationStarting += (s, request) => request.Cancel = !IsApp(request.Uri);
            browser.FrameNavigationStarting += (s, request) => request.Cancel = true;
            browser.DownloadStarting += (s, request) => request.Cancel = true;
            browser.WebMessageReceived += (s, message) =>
            {
                // Run file pickers and confirmations outside WebView2's callback.
                if (closing || !IsApp(message.Source) || !IsApp(browser.Source)) return;
                string json = message.WebMessageAsJson;
                if (json.StartsWith("\"", StringComparison.Ordinal))
                    BeginInvoke(new Action<string>(HandleCommand),message.TryGetWebMessageAsString());
                else if (usage != null && json.StartsWith("{", StringComparison.Ordinal))
                    BeginInvoke(new Action<string>(HandleCommand),json);
            };
            browser.NavigationCompleted += PageReady;
            browser.Navigate("https://" + Host + "/index.html" + route);
        }
        catch (Exception error) { Fail(error); }
    }

    static bool IsApp(string text)
    {
        Uri address;
        return Uri.TryCreate(text, UriKind.Absolute, out address) && address.Scheme == "https" &&
            address.IsDefaultPort && address.Host == Host && address.UserInfo.Length == 0 &&
            address.AbsolutePath == "/index.html" && address.Query.Length == 0;
    }

    async void PageReady(object sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (loaded || IsDisposed) return;
        if (!e.IsSuccess) { Fail(new Exception(e.WebErrorStatus.ToString())); return; }
        loaded = true;
        SendState();
        if (shot == null) return;
        try
        {
            await Task.Delay(1100);
            for (int i=0; i<160 && !IsDisposed && (receiveOnLaunch || receiver.Starting); ++i)
                await Task.Delay(100);
            await Task.Delay(200);
            if (IsDisposed) return;
            Directory.CreateDirectory(Path.GetDirectoryName(shot));
            using (var output = File.Create(shot))
                await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, output);
            Close();
        }
        catch (Exception error) { Fail(error); }
    }

    void Fail(Exception error)
    {
        if (IsDisposed) return;
        Environment.ExitCode = 1;
        if (shot == null && String.IsNullOrEmpty(readyEvent))
            MessageBox.Show(this, "无法打开悦投，请检查 Microsoft Edge WebView2 运行时和应用文件。\n\n" + error.Message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        else Console.Error.WriteLine(error);
        Close();
    }

    static string Json(bool value) { return value ? "true" : "false"; }

    void HandleCommand(string command)
    {
        if (closing) return;
        if (command.StartsWith("{", StringComparison.Ordinal)) {
            if (usage != null && IsApp(view.CoreWebView2.Source)) usage.Handle(command);
            return;
        }
        if (command.StartsWith("update:", StringComparison.Ordinal)) {
            updates.Handle(command.Substring(7));
            // A mounted React app asking for its initial state confirms more than
            // a successful HTTP load of the empty WebView host document.
            if (!String.IsNullOrEmpty(readyEvent) && readyEvent.StartsWith(@"Local\AirViewReady_", StringComparison.Ordinal)) {
                System.Threading.EventWaitHandle ready;
                if (System.Threading.EventWaitHandle.TryOpenExisting(readyEvent, out ready)) {
                    using (ready) ready.Set();
                }
                readyEvent = null;
            }
            return;
        }
        if (command.StartsWith("paired:", StringComparison.Ordinal)) {
            if (shot == null) PairedDevices.Handle(command.Substring(7), receiver.Stopped, Publish);
            else Publish("{\"type\":\"paired\",\"value\":{\"stopped\":false,\"devices\":[]}}");
            return;
        }
        if (command.StartsWith("library:", StringComparison.Ordinal)) { library.Handle(command.Substring(8)); return; }
        if (command.StartsWith("phone:", StringComparison.Ordinal)) { phone.Handle(command.Substring(6)); return; }
        if (command.StartsWith("dlna:", StringComparison.Ordinal)) { dlna.Handle(command.Substring(5)); return; }
        if (command.StartsWith("android:", StringComparison.Ordinal)) { if (shot == null) android.Handle(command.Substring(8)); return; }
        if (command.StartsWith("usb:", StringComparison.Ordinal)) { if (shot == null) usb.Handle(command.Substring(4)); return; }
        if (command.StartsWith("system:", StringComparison.Ordinal)) { desktop.Handle(command.Substring(7)); return; }
        if (command.StartsWith("lan:", StringComparison.Ordinal)) { desktop.Allow(command.Substring(4)); return; }
        if (command == "playing" || command == "resting") {receiver.DesktopPlaying(command == "playing");return;}
        if (command.StartsWith("receiver:", StringComparison.Ordinal)) {
            receiver.Handle(command.Substring(9));
            if (command == "receiver:sync" && receiveOnLaunch) {
                receiveOnLaunch = false;
                view.CoreWebView2.PostWebMessageAsJson("{\"type\":\"receive\"}");
            }
            return;
        }
        switch (command)
        {
            case "close": BeginInvoke(new Action(Close)); return;
            case "minimize": WindowState = FormWindowState.Minimized; return;
            case "maximize":
                if (fullscreen || mini) SetMode(false, false);
                else if (WindowState == FormWindowState.Maximized)
                {
                    WindowState = FormWindowState.Normal;
                    // The system frame removed by WM_NCCALCSIZE must not be added on restore.
                    if (!normalBounds.IsEmpty) Bounds = normalBounds;
                    normalBounds = Rectangle.Empty;
                }
                else
                {
                    normalBounds = Bounds;
                    WindowState = FormWindowState.Maximized;
                }
                break;
            case "pin": TopMost = !TopMost; break;
            case "fullscreen": SetMode(false, !fullscreen); break;
            case "mini": SetMode(!mini, false); break;
            case "drag":
                if (!fullscreen)
                {
                    ReleaseCapture();
                    Point mouse = Cursor.Position;
                    PostMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, (IntPtr)((mouse.X & 0xffff) | mouse.Y << 16));
                }
                return;
        }
        SendState();
    }

    internal void SetMiniOpacity(int percent) {
        miniOpacity=Math.Max(30,Math.Min(100,percent))/100.0;
        if (mini && shot==null) Opacity=miniOpacity;
    }

    void SetMode(bool nextMini, bool nextFull)
    {
        changingMode = true;
        var monitor = Screen.FromHandle(Handle);
        if (!mini && !fullscreen)
        {
            restoreMaximized = WindowState == FormWindowState.Maximized;
            restoreBounds = restoreMaximized ? RestoreBounds : Bounds;
            if (restoreMaximized && !normalBounds.IsEmpty) restoreBounds = normalBounds;
        }
        if (nextMini) { restorePinned = TopMost; TopMost = true; }
        else if (mini) TopMost = restorePinned;
        mini = nextMini;
        if (shot==null) Opacity=mini?miniOpacity:1;
        fullscreen = nextFull;
        WindowState = FormWindowState.Normal;
        UpdateBorder();
        if (mini)
        {
            var area = monitor.WorkingArea;
            Bounds = new Rectangle(area.Right - Px(504), area.Bottom - Px(324), Px(480), Px(300));
        }
        else if (fullscreen) Bounds = monitor.Bounds;
        else
        {
            Bounds = restoreBounds;
            if (restoreMaximized) WindowState = FormWindowState.Maximized;
        }
        changingMode = false;
    }

    void SendState()
    {
        if (!loaded || changingMode || IsDisposed || Disposing || WindowState == FormWindowState.Minimized) return;
        string state = "{\"maximized\":" + Json(WindowState == FormWindowState.Maximized) +
            ",\"pinned\":" + Json(TopMost) + ",\"fullscreen\":" + Json(fullscreen) + ",\"mini\":" + Json(mini) + "}";
        if (previousState == state) return;
        previousState = state;
        view.CoreWebView2.PostWebMessageAsJson(state);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateBorder();
        SendState();
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_NCCALCSIZE:
                m.Result = IntPtr.Zero;
                return;
            case WM_NCHITTEST:
                if (!fullscreen && WindowState == FormWindowState.Normal)
                {
                    Point mouse = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
                    int edge = Px(5), corner = Px(14);
                    bool left = mouse.X < corner, right = mouse.X >= ClientSize.Width - corner;
                    bool top = mouse.Y < corner, bottom = mouse.Y >= ClientSize.Height - corner;
                    // Native HTLEFT through HTBOTTOMRIGHT.
                    if (mouse.X < edge || mouse.X >= ClientSize.Width - edge ||
                        mouse.Y < edge || mouse.Y >= ClientSize.Height - edge)
                    {
                        m.Result = (IntPtr)(top ? (left ? 13 : right ? 14 : 12) :
                            bottom ? (left ? 16 : right ? 17 : 15) : left ? 10 : 11);
                        return;
                    }
                }
                break;
            case WM_GETMINMAXINFO:
                base.WndProc(ref m);
                var info = (MinMaxInfo)Marshal.PtrToStructure(m.LParam, typeof(MinMaxInfo));
                Screen monitor = Screen.FromHandle(m.HWnd);
                Rectangle area = fullscreen ? monitor.Bounds : monitor.WorkingArea;
                info.MaxPosition = new Point(area.Left - monitor.Bounds.Left, area.Top - monitor.Bounds.Top);
                info.MaxSize = new Point(area.Width, area.Height);
                info.MinTrack = new Point(Math.Min(area.Width, Px(mini ? 320 : 940)),
                    Math.Min(area.Height, Px(mini ? 200 : 645)));
                Marshal.StructureToPtr(info, m.LParam, false);
                return;
            case WM_DPICHANGED:
                dpi = m.WParam.ToInt32() & 0xffff;
                var bounds = (NativeRect)Marshal.PtrToStructure(m.LParam, typeof(NativeRect));
                Bounds = Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
                UpdateBorder();
                return;
        }
        base.WndProc(ref m);
    }
}
