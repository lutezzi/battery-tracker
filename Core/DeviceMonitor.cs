using BatteryTracker.Readers;

namespace BatteryTracker.Core;

/// <summary>Bir cihazın UI'da gösterilen durumu: son okuma + en son bilinen yüzde.</summary>
public sealed class DeviceState
{
    public required BatteryInfo Info { get; set; }
    public int? LastKnownPercent { get; set; }
    public DateTime? LastKnownAt { get; set; }
    public DateTime LastSeen { get; set; }
    public bool LowNotified { get; set; }

    public int? DisplayPercent => Info.Percent ?? LastKnownPercent;
    public bool IsStale => Info.Percent == null && LastKnownPercent != null;
}

/// <summary>Okuyucuları çalıştırır, sonuçları birleştirir ve son bilinen değerleri saklar.</summary>
public sealed class DeviceMonitor
{
    readonly IReadOnlyList<IBatteryReader> _readers = CreateReaders();
    readonly Dictionary<string, DeviceState> _states = new();
    static readonly string StorePath = Path.Combine(Log.Dir, "devices.json");

    /// <summary>Bu kadar süre hiç görünmeyen cihazlar listeden düşer.</summary>
    static readonly TimeSpan Forget = TimeSpan.FromDays(14);

    public DeviceMonitor() => LoadKnown();

    record Known(string Id, string Name, DeviceKind Kind, string Source, bool Approximate, int? Percent, DateTime? At, DateTime LastSeen);

    /// <summary>Uygulama yeniden açıldığında kapalı cihazlar da "çevrimdışı" olarak görünsün.</summary>
    void LoadKnown()
    {
        try
        {
            if (!File.Exists(StorePath)) return;
            var list = System.Text.Json.JsonSerializer.Deserialize<List<Known>>(File.ReadAllText(StorePath)) ?? [];
            foreach (var k in list)
                _states[k.Id] = new DeviceState
                {
                    Info = new BatteryInfo(k.Id, k.Name, k.Kind, null, false, false, k.Source, k.Approximate, "Bağlı değil"),
                    LastKnownPercent = k.Percent,
                    LastKnownAt = k.At,
                    LastSeen = k.LastSeen,
                };
        }
        catch (Exception e) { Log.Write("Bilinen cihazlar okunamadı: " + e.Message); }
    }

    void SaveKnown()
    {
        try
        {
            var list = _states.Values.Select(s => new Known(s.Info.Id, s.Info.Name, s.Info.Kind, s.Info.Source,
                s.Info.Approximate, s.LastKnownPercent, s.LastKnownAt, s.LastSeen)).ToList();
            Directory.CreateDirectory(Log.Dir);
            File.WriteAllText(StorePath, System.Text.Json.JsonSerializer.Serialize(list));
        }
        catch (Exception e) { Log.Write("Bilinen cihazlar kaydedilemedi: " + e.Message); }
    }

    public static IReadOnlyList<IBatteryReader> CreateReaders() =>
    [
        new BluetoothHfpReader(),
        new DualShock4Reader(allowBtExtendedMode: true),
        new LogitechHidppReader(),
    ];

    /// <summary>Arka plan iş parçacığında çağrılır.</summary>
    public IReadOnlyList<DeviceState> Poll()
    {
        var now = DateTime.Now;
        var seen = new HashSet<string>();
        foreach (var reader in _readers)
        {
            IReadOnlyList<BatteryInfo> infos;
            try { infos = reader.Read(); }
            catch (Exception e) { Log.Write($"{reader.Name} okunamadı: {e.Message}"); continue; }

            foreach (var info in infos)
            {
                // Aynı anahtar birden fazla yoldan gelirse (ör. kol hem USB hem BT) yüzdesi olanı tercih et.
                if (!seen.Add(info.Id) && info.Percent == null) continue;
                if (!_states.TryGetValue(info.Id, out var st))
                    _states[info.Id] = st = new DeviceState { Info = info };
                st.Info = info;
                st.LastSeen = now;
                if (info.Percent != null)
                {
                    st.LastKnownPercent = info.Percent;
                    st.LastKnownAt = now;
                }
            }
        }

        // Bu turda hiç görünmeyenler (ör. kol kapatıldı) bağlı değil olarak işaretlenir.
        foreach (var (id, st) in _states.ToList())
        {
            if (seen.Contains(id)) continue;
            if (now - st.LastSeen > Forget) { _states.Remove(id); continue; }
            st.Info = st.Info with { Percent = null, Connected = false, Charging = false, Note = "Bağlı değil" };
        }

        SaveKnown();
        return _states.Values
            .OrderByDescending(s => s.Info.Connected)
            .ThenBy(s => s.Info.Kind)
            .ThenBy(s => s.Info.Name)
            .ToList();
    }
}
