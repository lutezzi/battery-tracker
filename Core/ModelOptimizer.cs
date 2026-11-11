using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace BatteryTracker.Core;

/// <summary>
/// Sketchfab/Substance modelleri genelde 4K dokularla gelir: açıldığında GB'larca bellek yer.
/// Kartta model ~350 px göründüğü için dokuları MaxSize'a küçültüp önbelleğe yazar.
/// Orijinal dosyaya dokunmaz. Sadece .glb (tek dosya) için çalışır.
/// </summary>
public static class ModelOptimizer
{
    public const int MaxSize = 1024;
    static readonly string CacheDir = Path.Combine(Log.Dir, "model-cache");
    static readonly Dictionary<string, Task> Running = new();
    static readonly object Gate = new();

    /// <summary>Optimize edilmiş kopya hazırsa yolunu, gerek yoksa orijinali döner; hazırlanıyorsa null.</summary>
    public static string? Ready(string original)
    {
        if (!original.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) return original;
        var cached = CachePath(original);
        if (File.Exists(cached)) return cached;
        if (File.Exists(cached + ".skip")) return original; // zaten küçük
        return null;
    }

    /// <summary>Arka planda optimize eder; bitince onDone çağrılır.</summary>
    public static void Start(string original, Action onDone)
    {
        var key = CachePath(original);
        lock (Gate)
        {
            if (Running.ContainsKey(key)) return;
            Running[key] = Task.Run(() =>
            {
                try { Optimize(original, key); }
                catch (Exception e)
                {
                    Log.Write($"Model optimize edilemedi ({Path.GetFileName(original)}): {e.Message}");
                    TryWrite(key + ".skip"); // optimize edilemiyorsa orijinali kullan
                }
                finally
                {
                    lock (Gate) Running.Remove(key);
                    Memory.Trim();
                    onDone();
                }
            });
        }
    }

    static string CachePath(string original)
    {
        var fi = new FileInfo(original);
        var id = $"{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{MaxSize}";
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(id)))[..16];
        return Path.Combine(CacheDir, $"{Path.GetFileNameWithoutExtension(original)}-{hash}.glb");
    }

    static void TryWrite(string path)
    {
        try { Directory.CreateDirectory(CacheDir); File.WriteAllText(path, ""); } catch { }
    }

    static void Optimize(string src, string dst)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var data = File.ReadAllBytes(src);
        if (data.Length < 20 || BitConverter.ToUInt32(data, 0) != 0x46546C67) throw new InvalidDataException("GLB değil");

        int jsonLen = BitConverter.ToInt32(data, 12);
        var json = JsonNode.Parse(Encoding.UTF8.GetString(data, 20, jsonLen))!.AsObject();
        int binStart = 20 + jsonLen + 8;
        int binLen = data.Length > 20 + jsonLen ? BitConverter.ToInt32(data, 20 + jsonLen) : 0;

        var views = json["bufferViews"]?.AsArray() ?? [];
        var images = json["images"]?.AsArray() ?? [];

        // Hangi bufferView hangi görüntü?
        var imageViews = new Dictionary<int, JsonObject>();
        foreach (var im in images.OfType<JsonObject>())
            if (im["bufferView"] is JsonNode bv) imageViews[bv.GetValue<int>()] = im;

        var parts = new List<byte[]>();
        bool changed = false;
        for (int i = 0; i < views.Count; i++)
        {
            var v = views[i]!.AsObject();
            int off = v["byteOffset"]?.GetValue<int>() ?? 0;
            int len = v["byteLength"]!.GetValue<int>();
            if ((v["buffer"]?.GetValue<int>() ?? 0) != 0) throw new NotSupportedException("Birden fazla buffer");
            var bytes = data.AsSpan(binStart + off, len).ToArray();

            if (imageViews.TryGetValue(i, out var img))
            {
                var resized = Resize(bytes, out var mime);
                if (resized != null) { bytes = resized; img["mimeType"] = mime; changed = true; }
            }
            parts.Add(bytes);
        }

        if (!changed) { TryWrite(dst + ".skip"); return; }

        // Yeni BIN: her bufferView 4 bayta hizalı, sırayla.
        using var bin = new MemoryStream();
        for (int i = 0; i < parts.Count; i++)
        {
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            var v = views[i]!.AsObject();
            v["byteOffset"] = (int)bin.Length;
            v["byteLength"] = parts[i].Length;
            bin.Write(parts[i]);
        }
        while (bin.Length % 4 != 0) bin.WriteByte(0);
        json["buffers"]![0]!["byteLength"] = (int)bin.Length;
        json["buffers"]![0]!.AsObject().Remove("uri");

        var jsonBytes = Encoding.UTF8.GetBytes(json.ToJsonString());
        int jsonPad = (4 - jsonBytes.Length % 4) % 4;

        Directory.CreateDirectory(CacheDir);
        var tmp = dst + ".tmp";
        using (var fs = File.Create(tmp))
        using (var w = new BinaryWriter(fs))
        {
            int total = 12 + 8 + jsonBytes.Length + jsonPad + 8 + (int)bin.Length;
            w.Write(0x46546C67u); w.Write(2u); w.Write((uint)total);
            w.Write((uint)(jsonBytes.Length + jsonPad)); w.Write(0x4E4F534Au); w.Write(jsonBytes);
            for (int k = 0; k < jsonPad; k++) w.Write((byte)' ');
            w.Write((uint)bin.Length); w.Write(0x004E4942u); w.Write(bin.GetBuffer(), 0, (int)bin.Length);
        }
        File.Move(tmp, dst, true);

        // Eski önbellek kopyalarını (aynı model, farklı sürüm) temizle.
        var prefix = Path.GetFileNameWithoutExtension(src) + "-";
        foreach (var f in Directory.EnumerateFiles(CacheDir, prefix + "*"))
            if (!f.StartsWith(dst, StringComparison.OrdinalIgnoreCase)) try { File.Delete(f); } catch { }

        Log.Write($"Model optimize edildi: {Path.GetFileName(src)} {data.Length / 1_000_000} MB -> {new FileInfo(dst).Length / 1_000_000} MB ({sw.ElapsedMilliseconds} ms)");
    }

    /// <summary>MaxSize'dan büyükse küçültür; değilse null döner.</summary>
    static byte[]? Resize(byte[] bytes, out string mime)
    {
        mime = "";
        using var ms = new MemoryStream(bytes);
        using var src = Image.FromStream(ms, false, false);
        if (src.Width <= MaxSize && src.Height <= MaxSize) return null;

        double k = (double)MaxSize / Math.Max(src.Width, src.Height);
        int w = Math.Max(1, (int)Math.Round(src.Width * k)), h = Math.Max(1, (int)Math.Round(src.Height * k));
        bool alpha = Image.IsAlphaPixelFormat(src.PixelFormat);

        using var dst = new Bitmap(w, h, alpha ? PixelFormat.Format32bppArgb : PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var wrap = new ImageAttributes();
            wrap.SetWrapMode(WrapMode.TileFlipXY); // kenarlarda koyu çizgi olmasın
            g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, wrap);
        }

        using var outMs = new MemoryStream();
        if (alpha)
        {
            dst.Save(outMs, ImageFormat.Png);
            mime = "image/png";
        }
        else
        {
            var enc = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var p = new EncoderParameters(1);
            p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
            dst.Save(outMs, enc, p);
            mime = "image/jpeg";
        }
        return outMs.ToArray();
    }
}
