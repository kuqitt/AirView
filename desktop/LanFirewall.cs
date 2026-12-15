using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

internal static class LanFirewall
{
    const int Inbound = 1, Allow = 1, Block = 0, Tcp = 6, Udp = 17, Any = 256;
    const int Private = 2, Public = 4;
    const string Group = AirView.ProductTitle + " · 家庭网络";
    const string PolicyKey = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

    // MIB_IF_ROW2 (Windows x64); HardwareInterface is bit 0 of InterfaceAndOperStatusFlags.
    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    struct IfRow
    {
        [FieldOffset(8)] public int Index;
        [FieldOffset(12)] public Guid Id;
        [FieldOffset(1152)] public byte Flags;
    }
    [DllImport("iphlpapi.dll")]
    static extern uint GetIfEntry2(ref IfRow row);

    // The GUID returned by GetAdapterId is not representable by late-bound IDispatch.
    [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface INetworkConnection
    {
        [return: MarshalAs(UnmanagedType.Interface)] object GetNetwork();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
        int GetConnectivity();
        Guid GetConnectionId();
        Guid GetAdapterId();
    }

    sealed class Scope
    {
        public string Program, Adapter, Address, Subnet, Service;
        public string[] Ports;
        public int Profile;
    }

    static int ProfileFor(Guid adapter)
    {
        dynamic manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")));
        foreach (INetworkConnection connection in manager.GetNetworkConnections())
        {
            if (connection.GetAdapterId() != adapter || !connection.IsConnected()) continue;
            dynamic network = connection.GetNetwork();
            int category = network.GetCategory();
            return category == 0 ? Public : category == 1 ? Private : 0;
        }
        return 0;
    }

    internal static string SubnetMask(string address)
    {
        try {
            Scope scope = Resolve(address, "phone");
            return scope == null ? "" : scope.Subnet.Split('/')[1];
        } catch { return ""; }
    }

    static Scope Resolve(string address, string service)
    {
        if (service != "airplay" && service != "phone" && service != "dlna" && service != "android") return null;
        IPAddress ip;
        if (!IPAddress.TryParse(address, out ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != address) return null;
        byte[] bytes = ip.GetAddressBytes();
        int privatePrefix = bytes[0] == 10 ? 8 : bytes[0] == 172 && (bytes[1] & 240) == 16 ? 12 :
            bytes[0] == 192 && bytes[1] == 168 ? 16 : 0;
        if (privatePrefix == 0) return null;

        string path = service == "airplay" ? Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "receiver", AirView.ReceiverFile))
            : System.Windows.Forms.Application.ExecutablePath;
        if (!File.Exists(path) || new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network) return null;
        for (string dir = path; dir != null; dir = Path.GetDirectoryName(dir))
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return null;

        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || !nic.SupportsMulticast ||
                (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet && nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211)) continue;
            IPInterfaceProperties properties = nic.GetIPProperties();
            foreach (UnicastIPAddressInformation local in properties.UnicastAddresses)
            {
                if (!local.Address.Equals(ip)) continue;
                IfRow row = new IfRow { Index = properties.GetIPv4Properties().Index };
                if (GetIfEntry2(ref row) != 0 || (row.Flags & 1) == 0 || row.Id != new Guid(nic.Id)) continue;
                int profile = ProfileFor(row.Id);
                if (profile == 0) return null;
                byte[] mask = local.IPv4Mask.GetAddressBytes();
                uint bits = (uint)IPAddress.NetworkToHostOrder(BitConverter.ToInt32(mask, 0));
                if (bits < (UInt32.MaxValue << (32 - privatePrefix)) || bits > 0xfffffffc || (~bits & (~bits + 1)) != 0) return null;
                byte[] subnet = ip.GetAddressBytes();
                for (int n = 0; n < subnet.Length; ++n) subnet[n] &= mask[n];
                return new Scope { Program = path, Adapter = nic.Name, Address = address, Service = service,
                    Ports = service == "android" ? new[] { "7106", "7106" } : service == "phone" ? new[] { "7190" } : service == "dlna" ? new[] { "7191", "1900" } : new[] { "7100-7101", "7100-7102", "5353" },
                    Profile = profile, Subnet = new IPAddress(subnet) + "/" + local.IPv4Mask };
            }
        }
        return null;
    }

    static dynamic Create(string progId) { return Activator.CreateInstance(Type.GetTypeFromProgID(progId, true)); }

    static bool Same(string a, string b) { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

    static bool Broad(dynamic rule)
    {
        return rule.LocalAddresses == "*" && rule.RemoteAddresses == "*" && rule.Interfaces == null &&
            Same(rule.InterfaceTypes, "All") && String.IsNullOrEmpty(rule.ServiceName) &&
            (rule.Protocol == Any || (rule.LocalPorts == "*" && rule.RemotePorts == "*"));
    }

    // INetFwRule.Name is a display name, not a unique identifier. Only accept a
    // matching Windows-generated Query User ID; never delete a rule by name.
    static bool IsAutomaticBlock(Scope scope, dynamic rule)
    {
        if (!Broad(rule) || rule.Protocol == Any || rule.Profiles != scope.Profile || !String.IsNullOrEmpty(rule.Grouping)) return false;
        string prefix = rule.Protocol == Tcp ? "TCP Query User" : "UDP Query User";
        string profile = scope.Profile == Public ? "Public" : "Private";
        using (RegistryKey key = Registry.LocalMachine.OpenSubKey(PolicyKey))
        {
            if (key == null) return false;
            foreach (string id in key.GetValueNames())
            {
                Guid guid;
                if (id.Length != prefix.Length + 38 + scope.Program.Length || !id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    !Guid.TryParseExact(id.Substring(prefix.Length, 38), "B", out guid) || !id.EndsWith(scope.Program, StringComparison.OrdinalIgnoreCase)) continue;
                string data = key.GetValue(id) as string;
                if (data == null) continue;
                var fields = new HashSet<string>(data.Split('|'), StringComparer.OrdinalIgnoreCase);
                if (fields.Contains("App=" + scope.Program) && fields.Contains("Name=" + rule.Name) && fields.Contains("Desc=" + rule.Description) &&
                    fields.Contains("Action=Block") && fields.Contains("Dir=In") && fields.Contains("Active=TRUE") &&
                    fields.Contains("Protocol=" + rule.Protocol) && fields.Contains("Profile=" + profile)) return true;
            }
        }
        return false;
    }

    static string Destinations(Scope scope, int index) {
        return scope.Address + (index == 2 ? ",224.0.0.251" : scope.Service == "dlna" && index == 1 ? ",239.255.255.250" : "");
    }

    static int Covers(Scope scope, dynamic rule)
    {
        if (Broad(rule)) return rule.Protocol == Any ? 7 : rule.Protocol == Tcp ? 1 : 6;
        if (rule.Grouping != Group || rule.RemoteAddresses != scope.Subnet || rule.RemotePorts != "*" ||
            !Same(rule.InterfaceTypes, "All") || !String.IsNullOrEmpty(rule.ServiceName) ||
            rule.Profiles != scope.Profile || rule.EdgeTraversal) return 0;
        object[] adapters = rule.Interfaces as object[];
        if (adapters == null || adapters.Length != 1 || !Same(adapters[0] as string, scope.Adapter)) return 0;
        for (int i = 0; i < scope.Ports.Length; i++)
        {
            if (rule.Protocol != (i == 0 ? Tcp : Udp) || rule.LocalPorts != scope.Ports[i]) continue;
            if (((string)rule.LocalAddresses).Replace("/255.255.255.255", "") == Destinations(scope, i)) return 1 << i;
        }
        return 0;
    }

    static dynamic MakeRule(Scope scope, int index)
    {
        dynamic rule = Create("HNetCfg.FWRule");
        // Never reuse a display name from another installation or interface.
        rule.Name = AirView.ProductTitle + " · " + (index == 0 ? "TCP " : "UDP ") + scope.Ports[index] + " · " + Guid.NewGuid().ToString("N").Substring(0, 12);
        rule.Grouping = Group;
        rule.ApplicationName = scope.Program;
        rule.Protocol = index == 0 ? Tcp : Udp;
        rule.LocalPorts = scope.Ports[index];
        rule.LocalAddresses = Destinations(scope, index);
        rule.RemoteAddresses = scope.Subnet;
        rule.Interfaces = new object[] { scope.Adapter };
        rule.Profiles = scope.Profile;
        rule.Direction = Inbound;
        rule.Action = Allow;
        rule.EdgeTraversal = false;
        rule.Enabled = true;
        return rule;
    }

    static int Evaluate(string address, bool configure, string service)
    {
        Scope scope = Resolve(address, service);
        if (scope == null) return 2;
        dynamic policy = Create("HNetCfg.FwPolicy2");
        if (policy.BlockAllInboundTraffic[scope.Profile]) return 1;
        dynamic rules = policy.Rules;
        int covered = 0;
        var otherAllows = new HashSet<int>();
        var automatic = new List<dynamic>();
        var protocols = new HashSet<int>();
        foreach (dynamic rule in rules)
        {
            if (!Same(rule.ApplicationName, scope.Program) || !rule.Enabled || rule.Direction != Inbound || (rule.Profiles & scope.Profile) == 0) continue;
            int protocol = rule.Protocol;
            if (protocol != Tcp && protocol != Udp && protocol != Any) continue;
            if (protocol == Udp && service == "phone") continue;
            if (rule.Action == Block)
            {
                if (!configure || !protocols.Add(protocol) || !IsAutomaticBlock(scope, rule)) return 4;
                automatic.Add(rule);
            }
            else
            {
                int matches = Covers(scope, rule);
                if (matches == 0 || rule.Grouping != Group || Broad(rule)) otherAllows.Add(protocol);
                covered |= matches;
            }
        }
        int required = (1 << scope.Ports.Length) - 1;
        if (!configure) return (covered & required) == required ? 0 : 1;
        // Disabling an automatic deny must not revive a broader user-created allow.
        if (automatic.Count != 0 && (otherAllows.Contains(Any) || protocols.Overlaps(otherAllows) || policy.DefaultInboundAction[scope.Profile] != Block)) return 4;
        for (int i = 0; i < scope.Ports.Length; ++i)
            if ((covered & (1 << i)) == 0) rules.Add(MakeRule(scope, i));
        foreach (dynamic rule in automatic) rule.Enabled = false;
        return 0;
    }

    internal static int Inspect(string address, string service = "airplay")
    {
        try { return Evaluate(address, false, service); }
        catch { return 1; }
    }

    // 0 ready, 1 unavailable/policy restriction, 2 invalid target, 3 not elevated, 4 existing block.
    internal static int Configure(string address, string service = "airplay")
    {
        try
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 3;
            int result = Evaluate(address, true, service);
            return result == 0 && Inspect(address, service) != 0 ? 1 : result;
        }
        catch { return 1; }
    }
}
