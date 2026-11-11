using BatteryTracker.Core;
using HidSharp;

namespace BatteryTracker.Readers;

/// <summary>
/// DualShock 4 ve kendini DS4 olarak tanıtan klon kollar (ör. LF-PS4).
/// Pil, kolun sürekli gönderdiği giriş raporunun "status" baytında:
///   USB rapor 0x01 -> bayt 30,  Bluetooth rapor 0x11 -> bayt 32
///   alt 4 bit = seviye, bit 4 = kablo takılı.
/// </summary>
public sealed class DualShock4Reader(bool allowBtExtendedMode) : IBatteryReader
{
    public string Name => "PS4 kolu";

    const int SonyVid = 0x054C;
    static readonly int[] Ds4Pids = [0x05C4, 0x09CC, 0x0BA0];

    public IReadOnlyList<BatteryInfo> Read()
    {
        var list = new List<BatteryInfo>();
        foreach (var dev in DeviceList.Local.GetHidDevices(SonyVid).Where(d => Ds4Pids.Contains(d.ProductID)))
        {
            bool bt = dev.DevicePath.Contains("{00001124", StringComparison.OrdinalIgnoreCase);
            var info = TryRead(dev, bt);
            if (info != null) list.Add(info);
        }
        return list;
    }

    BatteryInfo? TryRead(HidDevice dev, bool bt)
    {
        if (!dev.TryOpen(out HidStream s)) return null;
        using (s)
        {
            s.ReadTimeout = 250;
            bool sentFeature = false;

            for (int i = 0; i < 12; i++)
            {
                byte[] r;
                try { r = s.Read(); }
                catch (TimeoutException) { continue; }
                catch (IOException) { return null; }

                byte? status = null;
                if (r.Length >= 33 && r[0] == 0x11) status = r[32];
                else if (!bt && r.Length >= 31 && r[0] == 0x01) status = r[30];

                if (status is byte st) return Build(dev, bt, st);

                // Bluetooth'ta kol kısa (0x01) modda ise pil bilgisi yok.
                // Feature 0x05 istemek kolu geniş (0x11) moda geçirir; Steam/DS4Windows da bunu yapar.
                if (bt && !sentFeature && r.Length > 0 && r[0] == 0x01)
                {
                    sentFeature = true;
                    if (!allowBtExtendedMode)
                        return new BatteryInfo(Key(dev, bt), Label(bt), DeviceKind.Controller, null, false, true,
                            "Bluetooth", Note: "Kısa modda, pil okunamıyor");
                    try
                    {
                        var buf = new byte[Math.Max(dev.GetMaxFeatureReportLength(), 41)];
                        buf[0] = 0x05;
                        s.GetFeature(buf);
                    }
                    catch (Exception e) { Log.Write("DS4 feature 0x05 hatası: " + e.Message); }
                }
            }
            return new BatteryInfo(Key(dev, bt), Label(bt), DeviceKind.Controller, null, false, true,
                bt ? "Bluetooth" : "USB", Note: "Yanıt yok");
        }
    }

    // Kol pili 9-12 kaba kademeyle bildirir ve kablo tak/çıkar anında voltaj oynadığı için
    // kademe bir aşağı/yukarı zıplayabilir (ör. şarjdayken 8 -> çıkar-tak -> 7).
    // Fiziksel olarak şarjdayken seviye düşemez, pildeyken yükselemez; bu yüzden aynı modda
    // yakın zamanda görülen değerin "yanlış yönüne" giden okumaları yok sayıyoruz.
    static readonly TimeSpan HoldWindow = TimeSpan.FromMinutes(15);
    readonly (int level, DateTime at)?[] _held = new (int, DateTime)?[2]; // [0] pil, [1] kablo
    byte? _lastRaw;

    int Stabilize(int level, bool cable)
    {
        int m = cable ? 1 : 0;
        var now = DateTime.Now;
        if (_held[m] is var (prev, at) && now - at < HoldWindow)
            level = cable ? Math.Max(level, prev) : Math.Min(level, prev);
        _held[m] = (level, now);
        return level;
    }

    BatteryInfo Build(HidDevice dev, bool bt, byte st)
    {
        int raw = st & 0x0F;
        bool cable = (st & 0x10) != 0;
        int level = Stabilize(raw, cable);
        if (_lastRaw != st)
        {
            _lastRaw = st;
            Log.Write($"DS4 ham: status=0x{st:X2} kademe={raw} kablo={cable} {(bt ? "BT" : "USB")} -> gösterilen kademe={level}");
        }
        // Linux hid-playstation ile aynı ölçek: iki modda da 0-10, kablodayken 10 ve üstü = dolu.
        // (Eski DS4Windows ölçeği - kabloda 0-11, pilde 0-8 - bu kolda kabloyu çekince %72 -> %100
        // sıçramasına yol açıyordu; kol pildeyken 9-10 bildiriyor.)
        int pct = Math.Min(10, level) * 10;
        bool charging = cable && level < 10;
        return new BatteryInfo(Key(dev, bt), Label(bt), DeviceKind.Controller, pct, charging, true,
            bt ? "Bluetooth" : "USB", Approximate: true, Note: cable && !charging ? "Dolu" : null);
    }

    // USB ve Bluetooth aynı kol olsa da ayrı yollar; tek satırda görünsün diye sabit anahtar.
    // (Aynı anda iki kol bağlanırsa ikisi tek satıra düşer; şimdilik tek kol varsayımı.)
    static string Key(HidDevice _, bool __) => "ds4";
    static string Label(bool _) => "PS4 Kol";
}
