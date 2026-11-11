namespace BatteryTracker.Core;

public enum DeviceKind { Headset, Controller, Mouse, Other }

/// <summary>Bir okuyucunun tek bir cihaz için döndürdüğü anlık sonuç.</summary>
/// <param name="Id">Cihazı oturumlar arası ayırt eden sabit anahtar.</param>
/// <param name="Percent">Okunamadıysa null (cihaz uykuda / bağlı değil).</param>
/// <param name="Approximate">Cihaz kaba adımlarla bildiriyorsa true (ör. PS4 kolu 10'luk).</param>
public sealed record BatteryInfo(
    string Id,
    string Name,
    DeviceKind Kind,
    int? Percent,
    bool Charging,
    bool Connected,
    string Source,
    bool Approximate = false,
    string? Note = null);

public interface IBatteryReader
{
    string Name { get; }
    IReadOnlyList<BatteryInfo> Read();
}
