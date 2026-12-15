using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class DesktopOptions : IDisposable
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly AirView owner;
    readonly Action<string> publish;
    readonly string settingsPath;
    readonly bool capture;
    NotifyIcon tray;
    bool exiting,allowing;
    sealed class Request {public string action {get;set;} public string label {get;set;} public bool enabled {get;set;} public int value {get;set;} }
    sealed class Placement {public int x,y,w,h;}
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);

    internal DesktopOptions(AirView owner,Action<string> publish,string directory,bool capture) {
        this.owner=owner; this.publish=publish; this.capture=capture;
        settingsPath=Path.Combine(directory,"window.json");
        if (capture) return;
        try {
            if (File.Exists(settingsPath)) {
                var p=json.Deserialize<Placement>(File.ReadAllText(settingsPath));
                var bounds=new Rectangle(p.x,p.y,p.w,p.h);
                var area=Screen.FromRectangle(bounds).WorkingArea;
                if (p.w>=800 && p.h>=500 && area.Contains(bounds)) owner.Bounds=bounds;
            }
        } catch { }
    }
    static string Display(Screen screen,int index) {return screen.Primary?"主显示器":"显示器 "+(index+1);}
    internal static string DisplayName(Screen target) {
        var screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; ++i) if (screens[i].DeviceName == target.DeviceName) return Display(screens[i], i);
        return "当前窗口所在屏幕";
    }
    internal static Screen Monitor(Form form,string label) {
        var screens=Screen.AllScreens;
        for (int i=0;i<screens.Length;i++) if(Display(screens[i],i)==label) return screens[i];
        return Screen.FromControl(form);
    }
    bool Startup {
        get {return String.Equals(Registry.GetValue(@"HKEY_CURRENT_USER\"+RunKey,AirView.ProductTitle,"") as string,"\""+Application.ExecutablePath+"\" --receive",StringComparison.OrdinalIgnoreCase);}
        set {
            using (var key=Registry.CurrentUser.CreateSubKey(RunKey)) {
                if (value) key.SetValue(AirView.ProductTitle,"\""+Application.ExecutablePath+"\" --receive");
                else if (Startup) key.DeleteValue(AirView.ProductTitle,false);
            }
        }
    }
    void Update() {
        string address=AirPlayReceiver.HomeAddress();
        var nic=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.GetIPProperties().UnicastAddresses.Any(a=>a.Address.ToString()==address));
        string network=nic==null?"未连接家庭网络":nic.NetworkInterfaceType==NetworkInterfaceType.Wireless80211?"无线网络":"有线网络";
        publish(json.Serialize(new {type="system",value=new {displays=Screen.AllScreens.Select(Display).ToArray(),network,address,computer=Environment.MachineName,autoStart=Startup}}));
    }
    void Show() {
        owner.Show();
        if (owner.WindowState==FormWindowState.Minimized) owner.WindowState=FormWindowState.Normal;
        owner.Activate();
    }
    void SetTray(bool enabled) {
        if (enabled && tray==null) {
            var menu=new ContextMenuStrip();
            menu.Items.Add("打开悦投",null,(s,e)=>Show());
            menu.Items.Add("开启 AirPlay 接收",null,(s,e)=>{Show();publish("{\"type\":\"receive\"}");});
            menu.Items.Add("退出悦投",null,(s,e)=>{exiting=true;owner.Close();});
            tray=new NotifyIcon {Icon=owner.Icon,Text=AirView.ProductTitle,ContextMenuStrip=menu};
            tray.DoubleClick+=(s,e)=>Show();
        }
        if (tray!=null) tray.Visible=enabled;
    }
    bool remember=true;
    internal void ExitForUpdate() { exiting = true; owner.Close(); }
    public bool Closing(FormClosingEventArgs e,Rectangle normal) {
        if (capture) return true;
        if (!exiting && tray!=null && tray.Visible && e.CloseReason==CloseReason.UserClosing) {
            e.Cancel=true;owner.Hide();return false;
        }
        try {
            if (!remember) File.Delete(settingsPath);
            else if (normal.Width>0 && normal.Height>0) {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
                File.WriteAllText(settingsPath,json.Serialize(new Placement{x=normal.X,y=normal.Y,w=normal.Width,h=normal.Height}));
            }
        } catch { }
        return true;
    }
    public void Handle(string payload) {
        try {
            Request request=json.Deserialize<Request>(payload);
            if (request.action=="sync") { Update();return; }
            if (capture) return;
            switch(request.action) {
                case "tray": SetTray(request.enabled);break;
                case "rememberWindow": remember=request.enabled;break;
                case "autoStart": Startup=request.enabled;Update();break;
                case "opacity": owner.SetMiniOpacity(request.value);break;
                case "display":
                    var target=Monitor(owner,request.label);
                    if (Screen.FromControl(owner).DeviceName!=target.DeviceName) {
                        var area=target.WorkingArea;
                        owner.WindowState=FormWindowState.Normal;
                        int w=Math.Min(owner.Width,area.Width), h=Math.Min(owner.Height,area.Height);
                        owner.Bounds=new Rectangle(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h);
                    }
                    break;
                case "monitorOff": SendMessage(owner.Handle,0x112,(IntPtr)0xF170,(IntPtr)2);break;
                case "sleep": if (!Application.SetSuspendState(PowerState.Suspend,false,false)) throw new InvalidOperationException();break;
                case "show": Show();break;
            }
        } catch {publish(json.Serialize(new {type="notice",value="Windows 未能完成操作，请检查系统设置。"}));}
    }
    public async void Allow(string payload) {
        if (capture) return;
        var service=json.Deserialize<Request>(payload).action;
        if (service!="phone" && service!="dlna" && service!="android") return;
        if (allowing) {
            publish(json.Serialize(new {type="lan",value=new {action=service,ok=false,message="已有网络权限请求正在处理，请稍后重试。"}}));
            return;
        }
        allowing=true;
        int status=1;
        try {
            status=await Task.Run(()=>{
                string lan=AirPlayReceiver.HomeAddress();
                if (LanFirewall.SubnetMask(lan)=="") return 2;
                if (LanFirewall.Inspect(lan,service)==0) return 0;
                var start=new ProcessStartInfo(Application.ExecutablePath,"--allow-lan "+lan+" "+service){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
                using (var helper=Process.Start(start)) { helper.WaitForExit();return helper.ExitCode; }
            });
        } catch {status=3;} finally {allowing=false;}
        string message=status==0?"已允许当前家庭网络，请用手机重新连接。":status==2?"未找到可用的家庭网卡。":status==3?"未获得管理员许可，网络权限未更改。":"请在 Windows 防火墙中检查 AirView 悦投 的网络权限。";
        publish(json.Serialize(new {type="lan",value=new {action=service,ok=status==0,message}}));
    }
    public void Dispose() {if (tray!=null) {tray.Visible=false;tray.ContextMenuStrip.Dispose();tray.Dispose();}}
}
