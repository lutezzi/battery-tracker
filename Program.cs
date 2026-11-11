using BatteryTracker.Core;
using BatteryTracker.UI;

namespace BatteryTracker;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Test modu: "BatteryTracker.exe --dump" tüm okuyucuları bir kez çalıştırıp sonucu yazdırır.
        if (args.Contains("--dump"))
        {
            var lines = new List<string>();
            foreach (var r in DeviceMonitor.CreateReaders())
            {
                try
                {
                    foreach (var b in r.Read())
                        lines.Add($"[{r.Name}] {b.Name} | %{b.Percent?.ToString() ?? "-"} | şarj={b.Charging} | bağlı={b.Connected} | {b.Source} | {b.Note}");
                }
                catch (Exception e) { lines.Add($"[{r.Name}] HATA: {e.Message}"); }
            }
            var text = string.Join(Environment.NewLine, lines);
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine(text);
            Directory.CreateDirectory(Log.Dir);
            File.WriteAllText(Path.Combine(Log.Dir, "dump.txt"), text);
            return 0;
        }

        // Test: "--screenshot dosya.png" arayüzü açar, ekran görüntüsü alır ve kapanır.
        int si = Array.IndexOf(args, "--screenshot");
        string? screenshot = si >= 0 && si + 1 < args.Length ? Path.GetFullPath(args[si + 1]) : null;

        using var mutex = new Mutex(true, @"Local\lutezzi-BatteryTracker", out bool first);
        if (!first && screenshot == null)
        {
            // Zaten çalışıyorsa açık olan pencereyi öne getir.
            using var show = EventWaitHandle.OpenExisting(@"Local\lutezzi-BatteryTracker-show");
            show.Set();
            return 0;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("UI hatası: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Kritik hata: " + e.ExceptionObject);

        ApplicationConfiguration.Initialize();
        var app = new TrayApp(startMinimized: args.Contains("--minimized"), screenshot);

        if (screenshot == null)
        {
            var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\lutezzi-BatteryTracker-show");
            var ctx = SynchronizationContext.Current!;
            ThreadPool.RegisterWaitForSingleObject(show, (_, _) => ctx.Post(_ => app.ShowWindow(), null), null, -1, false);
        }
        Application.Run(app);
        return 0;
    }
}
