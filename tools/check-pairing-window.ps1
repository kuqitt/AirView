param([string]$Exe = (Join-Path $PSScriptRoot '..\dist\AirView.exe'))

# Run in a disposable Windows PowerShell host: powershell.exe -NoProfile -STA -File tools/check-pairing-window.ps1
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $Exe).Path
Add-Type -ReferencedAssemblies System.Windows.Forms,System.Drawing,System.Web.Extensions -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

public sealed class PairingWindowCheck {
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError=true)] static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    static volatile string stage = "start";

    // Never switch the interactive desktop. Fail before creating any window if isolation is unavailable.
    public static void Run(string path) {
        IntPtr desktop = CreateDesktop("AirViewTest" + Guid.NewGuid().ToString("N"), IntPtr.Zero, IntPtr.Zero,
            0, 0x0001 | 0x0002 | 0x0040 | 0x0080, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            // Await disposal of our windows, not COM teardown on a desktop with no shell.
            // The disposable PowerShell process releases the worker's STA when it exits.
            var done = new TaskCompletionSource<Exception>();
            var worker = new Thread(() => {
                try {
                    stage = "desktop";
                    if (!SetThreadDesktop(desktop)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    Require(SetThreadDpiAwarenessContext(new IntPtr(-4)) != IntPtr.Zero, "Cannot enable PerMonitorV2");
                    stage = "fixture";
                    try { new PairingWindowCheck().Exercise(path); }
                    finally { Application.ExitThread(); }
                    done.SetResult(null);
                } catch (Exception error) { done.SetResult(error.GetBaseException()); }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            if (!done.Task.Wait(30000)) throw new TimeoutException("Prompt test timed out at " + stage);
            if (done.Task.Result != null) throw done.Task.Result;
        } finally { CloseDesktop(desktop); }
    }

    const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    Type type;
    object receiver;
    Form owner;
    System.Windows.Forms.Timer timer;
    public sealed class AirPlay { public string pin, message, state; }
    public sealed class Envelope { public AirPlay value; }
    AirPlay view;
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly string sample = new Random().Next(1, 1000).ToString("D4", CultureInfo.InvariantCulture);

    static void Require(bool ok, string description) {
        if (!ok) throw new InvalidOperationException(description);
    }
    FieldInfo Field(string name) { return type.GetField(name, Flags); }
    void Send(string line) {
        stage = line.Split(' ')[0];
        type.GetMethod("Event", Flags).Invoke(receiver, new object[] { "AIRVIEW " + line });
    }
    void Handle(string action) {
        stage = action;
        type.GetMethod("Handle", Flags).Invoke(receiver, new object[] { json.Serialize(new { action }) });
    }
    Form CheckVisible(string expected) {
        stage = "paint";
        Application.DoEvents();
        var form = (Form)Field("prompt").GetValue(receiver);
        Require(form != null && form.Visible && IsWindowVisible(form.Handle), "No visible prompt");
        Require(!owner.Visible && form.Owner == null && form.TopMost && !form.ShowInTaskbar, "Prompt not independent of the hidden player");
        Require(Screen.FromControl(form).WorkingArea.Contains(form.Bounds), "Prompt outside working area");
        Require(view.state == "connecting" && view.pin == expected && timer.Enabled, "Missing pending code in the UI");
        Require(!form.Text.Contains(expected) && !view.message.Contains(expected), "Code leaked to title or status text");
        var digits = (Label)form.GetType().GetField("digits", Flags).GetValue(form);
        Require(digits.Visible && digits.Text == expected, "Incorrect code or lost leading zero");
        Size need = TextRenderer.MeasureText(digits.Text, digits.Font);
        Require(form.ClientRectangle.Contains(digits.Bounds) && digits.ClientSize.Width >= need.Width &&
            digits.ClientSize.Height >= need.Height, "Code does not fit its label");
        foreach (Control other in form.Controls)
            Require(other == digits || !other.Bounds.IntersectsWith(digits.Bounds), "Code overlaps another label");
        return form;
    }
    void CheckCleared(Form form, string reason) {
        stage = "clear " + reason;
        Require(form.IsDisposed && !timer.Enabled && view.pin == "" && (string)Field("pin").GetValue(receiver) == "",
            "Prompt, timer or pending code not cleared: " + reason);
    }

    void Exercise(string path) {
        stage = "load";
        type = Assembly.LoadFrom(path).GetType("AirPlayReceiver", true);
        stage = "owner";
        using (owner = new Form()) {
            stage = "receiver";
            owner.ShowInTaskbar = false;
            owner.CreateControl();
            Action<string> publish = m => view = json.Deserialize<Envelope>(m).value;
            receiver = Activator.CreateInstance(type, owner, publish);
            timer = (System.Windows.Forms.Timer)Field("pinTimer").GetValue(receiver);
            Field("name").SetValue(receiver, "AirView test");
            Field("state").SetValue(receiver, "starting");
            TextWriter output = Console.Out, errors = Console.Error;
            var log = new StringWriter();
            string replacement = "1" + sample.Substring(1);
            Console.SetOut(log); Console.SetError(log);
            try {
                Send("READY");
                Send("PIN " + sample);
                Send("IDLE"); // A phone can reconnect on another socket before the first paint.
                Send("READY"); // A late startup notification cannot invalidate the displayed challenge.
                var first = CheckVisible(sample);
                stage = "close";
                first.Close();
                Require(first.IsDisposed && timer.Enabled && view.pin == sample, "Dismissal lost pending challenge");
                // Only satisfy the running-receiver guard. No process is started or attached to.
                using (var stub = new Process()) {
                    Field("process").SetValue(receiver, stub);
                    try { Handle("code"); }
                    finally { Field("process").SetValue(receiver, null); }
                }
                var reopened = CheckVisible(sample);
                Send("PIN " + replacement);
                var updated = CheckVisible(replacement);
                Require(reopened == updated || !reopened.Visible, "Stale prompt is still visible after a code change");
                Send("AUTH"); CheckCleared(updated, "AUTH");
                foreach (string reason in new[] { "DENIED", "PIN_FAILED", "CLIENT", "AUDIO", "timeout", "stop" }) {
                    Send("IDLE");
                    Send("PIN " + sample);
                    var prompt = CheckVisible(sample);
                    if (reason == "timeout") {
                        int original = timer.Interval;
                        timer.Interval = 40;
                        var clock = Stopwatch.StartNew();
                        while (timer.Enabled && clock.ElapsedMilliseconds < 2000) {
                            Application.DoEvents(); Thread.Sleep(10);
                        }
                        timer.Interval = original;
                    } else if (reason == "stop") Handle("stop");
                    else if (reason == "CLIENT") Send("CLIENT " + Convert.ToBase64String(new byte[] { 65 }));
                    else Send(reason);
                    CheckCleared(prompt, reason);
                }
            } finally {
                stage = "dispose receiver";
                try { ((IDisposable)receiver).Dispose(); }
                finally { Console.SetOut(output); Console.SetError(errors); }
            }
            stage = "privacy";
            Require(!log.ToString().Contains(sample) && !log.ToString().Contains(replacement), "Code logged to console");
            stage = "owner dispose";
        }
    }
}
'@
[PairingWindowCheck]::Run($path)
Write-Output 'Pairing window OK: hidden player, placement, leading zero, IDLE, late READY, reopen, replacement, AUTH, DENIED, PIN_FAILED, CLIENT, AUDIO, timeout, stop and console privacy.'
