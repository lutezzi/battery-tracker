using System.Text;
using BatteryTracker.Core;
using HidSharp;

namespace BatteryTracker.Readers;

/// <summary>
/// Logitech LIGHTSPEED / Unifying / Bolt alıcısına bağlı cihazların pilini HID++ 2.0 ile okur
/// (G HUB ve Solaar'ın kullandığı protokol). Desteklenen özellikler:
///   0x1000 Battery Status, 0x1001 Battery Voltage, 0x1004 Unified Battery.
/// </summary>
public sealed class LogitechHidppReader : IBatteryReader
{
    public string Name => "Logitech HID++";

    const int LogitechVid = 0x046D;
    const byte SwId = 0x0A;

    public IReadOnlyList<BatteryInfo> Read()
    {
        var list = new List<BatteryInfo>();
        var all = DeviceList.Local.GetHidDevices(LogitechVid).ToList();

        // Aynı alıcının kısa (FF00:0001) ve uzun (FF00:0002) HID++ koleksiyonlarını eşleştir.
        var groups = all
            .Select(d => (dev: d, usage: TopUsage(d)))
            .Where(x => x.usage is 0xFF000001 or 0xFF000002)
            .GroupBy(x => InterfaceKey(x.dev.DevicePath));

        foreach (var g in groups)
        {
            var shortDev = g.FirstOrDefault(x => x.usage == 0xFF000001).dev;
            var longDev = g.FirstOrDefault(x => x.usage == 0xFF000002).dev;
            if (shortDev == null || longDev == null) continue;
            if (!shortDev.TryOpen(out HidStream hs)) continue;
            if (!longDev.TryOpen(out HidStream hl)) { hs.Dispose(); continue; }
            using (hs) using (hl)
            {
                var ch = new Channel(hs, hl);
                // Alıcıda 1-6 arası slot; doğrudan bağlı cihazlar 0xFF kullanır.
                byte[] indices = shortDev.ProductID is 0xC52B or 0xC532 or 0xC534 or 0xC539 or 0xC53A or 0xC53F
                                   or 0xC545 or 0xC547 or 0xC548 or 0xC54D
                    ? [1, 2, 3, 4, 5, 6]
                    : [0xFF];
                foreach (var idx in indices)
                {
                    try
                    {
                        var info = ReadDevice(ch, idx, shortDev);
                        if (info != null) list.Add(info);
                    }
                    catch (Exception e) { Log.Write($"HID++ cihaz {idx}: {e.Message}"); }
                }
            }
        }
        return list;
    }

    static BatteryInfo? ReadDevice(Channel ch, byte dev, HidDevice receiver)
    {
        // Root.getFeature(0x0001) ile cihazın var olup uyanık olduğunu anla.
        var ping = ch.Request(dev, 0x00, 0, 0x00, 0x01);
        string id = $"logi:{receiver.ProductID:X4}:{dev}";
        if (ping.Status == ReplyStatus.Error)
        {
            // 0x08 = slotta cihaz yok; başka hata kodu = cihaz eşli ama uykuda/kapalı.
            if (ping.ErrorCode == 0x08) return null;
            return new BatteryInfo(id, "Logitech cihaz", DeviceKind.Mouse, null, false, false, "LIGHTSPEED",
                Note: "Uykuda / kapalı");
        }
        if (ping.Status != ReplyStatus.Ok) return null;

        string name = GetName(ch, dev) ?? "Logitech cihaz";
        DeviceKind kind = GetKind(ch, dev);

        int? pct = null; bool charging = false; string? note = null;

        if (FeatureIndex(ch, dev, 0x1004) is byte iu && ch.Request(dev, iu, 1) is { Status: ReplyStatus.Ok } ru)
        {
            pct = ru.Data[0] == 0 ? LevelToPercent(ru.Data[1]) : ru.Data[0];
            charging = ru.Data[2] is 1 or 2;
            if (ru.Data[2] == 3) note = "Dolu";
        }
        else if (FeatureIndex(ch, dev, 0x1000) is byte ib && ch.Request(dev, ib, 0) is { Status: ReplyStatus.Ok } rb)
        {
            pct = rb.Data[0];
            charging = rb.Data[2] is 1 or 2 or 4;
            if (rb.Data[2] == 3) note = "Dolu";
        }
        else if (FeatureIndex(ch, dev, 0x1001) is byte iv && ch.Request(dev, iv, 0) is { Status: ReplyStatus.Ok } rv)
        {
            int mv = (rv.Data[0] << 8) | rv.Data[1];
            charging = (rv.Data[2] & 0x80) != 0;
            pct = VoltageToPercent(mv);
            note = $"{mv / 1000.0:0.00} V";
        }
        else note = "Pil bilgisi desteklenmiyor";

        return new BatteryInfo(id, name, kind, pct is null ? null : Math.Clamp(pct.Value, 0, 100), charging, true,
            "LIGHTSPEED", Note: note);
    }

    static byte? FeatureIndex(Channel ch, byte dev, ushort feature)
    {
        var r = ch.Request(dev, 0x00, 0, (byte)(feature >> 8), (byte)feature);
        return r.Status == ReplyStatus.Ok && r.Data[0] != 0 ? r.Data[0] : null;
    }

    static string? GetName(Channel ch, byte dev)
    {
        if (FeatureIndex(ch, dev, 0x0005) is not byte i) return null;
        var c = ch.Request(dev, i, 0);
        if (c.Status != ReplyStatus.Ok) return null;
        int len = c.Data[0];
        var sb = new StringBuilder();
        while (sb.Length < len)
        {
            var p = ch.Request(dev, i, 1, (byte)sb.Length);
            if (p.Status != ReplyStatus.Ok) break;
            int before = sb.Length;
            foreach (var b in p.Data) { if (b == 0 || sb.Length >= len) break; sb.Append((char)b); }
            if (sb.Length == before) break;
        }
        return sb.Length > 0 ? sb.ToString().Trim() : null;
    }

    static DeviceKind GetKind(Channel ch, byte dev)
    {
        if (FeatureIndex(ch, dev, 0x0005) is not byte i) return DeviceKind.Mouse;
        var r = ch.Request(dev, i, 2);
        if (r.Status != ReplyStatus.Ok) return DeviceKind.Mouse;
        return r.Data[0] switch { 3 or 4 or 5 => DeviceKind.Mouse, 8 => DeviceKind.Headset, 9 => DeviceKind.Controller, _ => DeviceKind.Other };
    }

    static int LevelToPercent(byte flags) =>
        (flags & 0x08) != 0 ? 90 : (flags & 0x04) != 0 ? 50 : (flags & 0x02) != 0 ? 20 : (flags & 0x01) != 0 ? 5 : 0;

    // Şarjlı Li-ion pil için yaklaşık eğri (Solaar'daki tabloya benzer).
    static int VoltageToPercent(int mv)
    {
        (int mv, int pct)[] t = [(4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60), (3811, 50),
                                 (3778, 40), (3751, 30), (3717, 20), (3671, 10), (3646, 5), (3500, 0)];
        if (mv >= t[0].mv) return 100;
        for (int k = 1; k < t.Length; k++)
            if (mv >= t[k].mv)
                return t[k].pct + (mv - t[k].mv) * (t[k - 1].pct - t[k].pct) / (t[k - 1].mv - t[k].mv);
        return 0;
    }

    static uint? TopUsage(HidDevice d)
    {
        try { return d.GetReportDescriptor().DeviceItems.FirstOrDefault()?.Usages.GetAllValues().FirstOrDefault(); }
        catch { return null; }
    }

    // "...pid_c53f&mi_02&col01#8&2afe6753&0&0000#..." ile "...&mi_02&col02#8&2afe6753&0&0001#..."
    // aynı arayüzdür; "&col" öncesi kısım + örnek kimliğinin son parçası hariç eşleştirilir.
    static string InterfaceKey(string path)
    {
        var p = path.ToLowerInvariant();
        int i = p.IndexOf("&col", StringComparison.Ordinal);
        if (i < 0) return p;
        int hash = p.IndexOf('#', i);
        string inst = hash < 0 ? "" : p[(hash + 1)..];
        int amp = inst.LastIndexOf('&');
        return p[..i] + "#" + (amp < 0 ? inst : inst[..amp]);
    }

    enum ReplyStatus { Ok, Error, Timeout }
    readonly record struct Reply(ReplyStatus Status, byte[] Data, byte ErrorCode);

    /// <summary>Kısa koleksiyona yazar, yanıtı hem kısa hem uzun koleksiyondan bekler.</summary>
    sealed class Channel(HidStream shortStream, HidStream longStream)
    {
        public Reply Request(byte dev, byte feat, byte func, params byte[] args)
        {
            var msg = new byte[7];
            msg[0] = 0x10; msg[1] = dev; msg[2] = feat; msg[3] = (byte)((func << 4) | SwId);
            Array.Copy(args, 0, msg, 4, Math.Min(3, args.Length));
            shortStream.Write(msg);

            shortStream.ReadTimeout = 40;
            longStream.ReadTimeout = 40;
            var end = DateTime.UtcNow.AddMilliseconds(1200);
            while (DateTime.UtcNow < end)
            {
                foreach (var s in new[] { longStream, shortStream })
                {
                    byte[] r;
                    try { r = s.Read(); } catch (TimeoutException) { continue; }
                    if (r.Length < 7 || (r[0] != 0x10 && r[0] != 0x11) || r[1] != dev) continue;
                    if ((r[2] == 0x8F || r[2] == 0xFF) && r[3] == feat)
                        return new Reply(ReplyStatus.Error, [], r[5]);
                    if (r[2] == feat && (r[3] & 0x0F) == SwId && (r[3] >> 4) == func)
                        return new Reply(ReplyStatus.Ok, r[4..], 0);
                }
            }
            return new Reply(ReplyStatus.Timeout, [], 0);
        }
    }
}
