namespace BatteryTracker.Core;

/// <summary>
/// Exe'nin yanındaki "Models" klasöründen cihazlara 3D model eşler.
/// Önce cihaza özel dosya (ör. g305.glb), yoksa tür geneli (ör. mouse.glb) aranır.
/// </summary>
public static class ModelLibrary
{
    public static string Dir => Path.Combine(AppContext.BaseDirectory, "Models");
    static readonly string[] Exts = [".glb", ".gltf"];

    public static void EnsureFolder()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var readme = Path.Combine(Dir, "BENI-OKU.txt");
            if (!File.Exists(readme))
                File.WriteAllText(readme,
                    """
                    Bu klasöre .glb (veya .gltf) 3D modelleri koy, uygulama otomatik kullanır.
                    Alt klasörler de taranır (Sketchfab indirmesini klasörüyle atabilirsin).
                    Dosya adları:

                      g305.glb            -> Logitech G305
                      jbl-tune510bt.glb   -> JBL Tune 510BT
                      ps4-controller.glb  -> PS4 kolu

                    Tür geneli yedekler (cihaza özel dosya yoksa):
                      mouse.glb, headset.glb, controller.glb, device.glb

                    Model ortalanır ve otomatik boyutlandırılır. Yön yanlışsa aynı ada
                    ".json" uzantılı bir dosya ekleyip döndürebilirsin, örnek g305.json:
                      { "rotateX": -90, "rotateY": 0, "rotateZ": 0, "scale": 1.0 }
                    """);
        }
        catch (Exception e) { Log.Write("Models klasörü oluşturulamadı: " + e.Message); }
    }

    public static IEnumerable<string> CandidateKeys(BatteryInfo i)
    {
        var n = i.Name.ToUpperInvariant();
        if (n.Contains("G305")) yield return "g305";
        if (n.Contains("510BT")) yield return "jbl-tune510bt";
        if (i.Id == "ds4") yield return "ps4-controller";
        yield return i.Kind switch
        {
            DeviceKind.Mouse => "mouse",
            DeviceKind.Headset => "headset",
            DeviceKind.Controller => "controller",
            _ => "device",
        };
    }

    /// <summary>
    /// Bulunursa Models'a göre göreli yol (ör. "g305.glb" ya da "dualshock-4/source/ps4-controller.glb")
    /// ve değişiklik zamanı döner. Önce ana klasöre, sonra alt klasörlere bakar
    /// (Sketchfab indirmeleri klasörüyle birlikte atılabilsin diye).
    /// </summary>
    public static (string file, long version)? Find(BatteryInfo i)
    {
        if (!Directory.Exists(Dir)) return null;
        foreach (var key in CandidateKeys(i))
            foreach (var ext in Exts)
            {
                var p = Path.Combine(Dir, key + ext);
                if (!File.Exists(p))
                {
                    try
                    {
                        p = Directory.EnumerateFiles(Dir, key + ext, SearchOption.AllDirectories)
                            .OrderBy(x => x.Length).FirstOrDefault() ?? "";
                    }
                    catch { p = ""; }
                }
                if (File.Exists(p))
                    return (Path.GetRelativePath(Dir, p).Replace('\\', '/'), File.GetLastWriteTimeUtc(p).Ticks);
            }
        return null;
    }

    /// <summary>Modelin yanındaki aynı adlı .json (ya da Models kökündeki) döndürme/ölçek ayarı.</summary>
    public static string? ReadTransform(string modelFile)
    {
        var name = Path.GetFileNameWithoutExtension(modelFile) + ".json";
        var beside = Path.Combine(Dir, Path.GetDirectoryName(modelFile) ?? "", name);
        var root = Path.Combine(Dir, name);
        try
        {
            if (File.Exists(beside)) return File.ReadAllText(beside);
            if (File.Exists(root)) return File.ReadAllText(root);
        }
        catch { }
        return null;
    }

    /// <summary>URL'de kullanılacak hali: her klasör adı ayrı ayrı kodlanır.</summary>
    public static string ToUrl(string relative) =>
        "models/" + string.Join('/', relative.Split('/').Select(Uri.EscapeDataString));

    /// <summary>models/ altındaki isteği güvenli şekilde dosya yoluna çevirir (klasör dışına çıkamaz).</summary>
    public static string? Resolve(string relative)
    {
        try
        {
            var full = Path.GetFullPath(Path.Combine(Dir, Uri.UnescapeDataString(relative)));
            var root = Path.GetFullPath(Dir) + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
        }
        catch { return null; }
    }
}
