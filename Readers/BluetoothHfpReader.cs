using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using BatteryTracker.Core;

namespace BatteryTracker.Readers;

/// <summary>
/// Klasik Bluetooth kulaklık/hoparlörlerin HFP üzerinden Windows'a bildirdiği pil yüzdesini okur
/// (Ayarlar > Bluetooth'ta görünen değerin aynısı). Örn: JBL Tune 510BT.
/// </summary>
public sealed partial class BluetoothHfpReader : IBatteryReader
{
    public string Name => "Bluetooth (HFP)";

    static readonly DEVPROPKEY BatteryKey = new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
    static readonly DEVPROPKEY IsConnectedKey = new(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);
    static readonly DEVPROPKEY FriendlyNameKey = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    static readonly DEVPROPKEY DeviceDescKey = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);

    [GeneratedRegex(@"[&_]([0-9A-F]{12})_C[0-9A-F]+$", RegexOptions.IgnoreCase)]
    private static partial Regex MacInProfileId();

    public IReadOnlyList<BatteryInfo> Read()
    {
        var ids = GetDeviceIds("BTHENUM");
        var results = new Dictionary<string, BatteryInfo>();

        foreach (var id in ids)
        {
            if (!id.StartsWith(@"BTHENUM\{", StringComparison.OrdinalIgnoreCase)) continue;
            if (CM_Locate_DevNodeW(out var inst, id, 0) != 0) continue;
            var raw = GetProperty(inst, BatteryKey);
            if (raw is not { Length: > 0 }) continue;

            var m = MacInProfileId().Match(id);
            if (!m.Success) continue;
            var mac = m.Groups[1].Value.ToUpperInvariant();
            if (results.ContainsKey(mac)) continue;

            // Asıl cihaz düğümü: BTHENUM\DEV_<MAC>\...
            string name = mac;
            bool connected = false;
            var devId = ids.FirstOrDefault(x => x.StartsWith($@"BTHENUM\DEV_{mac}", StringComparison.OrdinalIgnoreCase));
            if (devId != null && CM_Locate_DevNodeW(out var devInst, devId, 0) == 0)
            {
                name = GetString(devInst, FriendlyNameKey) ?? GetString(devInst, DeviceDescKey) ?? name;
                var c = GetProperty(devInst, IsConnectedKey);
                connected = c is { Length: > 0 } && c[0] != 0;
            }

            int pct = Math.Clamp((int)raw[0], 0, 100);
            results[mac] = new BatteryInfo(
                Id: "bt-hfp:" + mac,
                Name: name,
                Kind: DeviceKind.Headset,
                Percent: connected ? pct : null,   // bağlı değilken Windows'taki değer bayat kalır
                Charging: false,                   // HFP şarj durumunu bildirmiyor
                Connected: connected,
                Source: "Bluetooth",
                Note: connected ? null : "Bağlı değil");
        }
        return results.Values.ToList();
    }

    // ---------- CfgMgr32 ----------

    static List<string> GetDeviceIds(string enumerator)
    {
        const uint flags = 0x1 /*FILTER_ENUMERATOR*/ | 0x100 /*FILTER_PRESENT*/;
        if (CM_Get_Device_ID_List_SizeW(out var len, enumerator, flags) != 0 || len == 0) return [];
        var buf = new char[len];
        if (CM_Get_Device_ID_ListW(enumerator, buf, len, flags) != 0) return [];
        return new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    static byte[]? GetProperty(uint inst, DEVPROPKEY key)
    {
        uint size = 0;
        var k = key;
        int cr = CM_Get_DevNode_PropertyW(inst, ref k, out _, null, ref size, 0);
        if (cr != 0x1A /*CR_BUFFER_SMALL*/ || size == 0) return null;
        var buf = new byte[size];
        return CM_Get_DevNode_PropertyW(inst, ref k, out _, buf, ref size, 0) == 0 ? buf : null;
    }

    static string? GetString(uint inst, DEVPROPKEY key)
    {
        var b = GetProperty(inst, key);
        return b == null ? null : Encoding.Unicode.GetString(b).TrimEnd('\0');
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct DEVPROPKEY(Guid fmtid, uint pid)
    {
        public readonly Guid Fmtid = fmtid;
        public readonly uint Pid = pid;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_List_SizeW(out uint len, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint len, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint devInst, string id, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, out uint type,
        [Out] byte[]? buffer, ref uint size, uint flags);
}
