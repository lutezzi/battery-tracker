# BatteryTracker


Kablosuz cihazlarının (kulaklık, oyun kolu, mouse) pilini 3D modellerle gösteren, sistem tepsisinde çalışan Windows uygulaması.

> **English:** A Windows tray app that shows the battery level of your wireless devices (Bluetooth headsets, PS4 controllers, Logitech mice) in a dark UI with 3D device models. Built with C# / .NET 9, WebView2 and Three.js. The UI is in Turkish.

![BatteryTracker ekran görüntüsü](docs/screenshot.png)

## Özellikler

- Bluetooth kulaklık, PS4 kolu ve Logitech kablosuz mouse pilini tek pencerede gösterir
- Her cihaz için döndürülebilir 3D model (kendi `.glb` dosyanı ekleyebilirsin)
- Tepside çalışır; tepsi ikonu en düşük pilli cihazı gösterir
- Pil ayarladığın eşiğin altına düşünce Windows bildirimi atar
- Şarj durumunu gösterir
- Pencere açıkken 5 saniyede bir, tepsideyken 30 saniyede bir okur; cihaz takılıp çıkınca hemen yeniler
- Kapalı cihazlar son bilinen değerle "çevrimdışı" olarak görünür (14 gün hatırlanır)
- Windows ile birlikte başlatma seçeneği
- Kurulum gerektirmeyen tek dosya exe

## Desteklenen cihazlar

| Cihaz tipi | Nasıl okunuyor | Dosya |
|---|---|---|
| Bluetooth kulaklık / hoparlör (HFP), ör. JBL Tune 510BT | Windows'un sakladığı pil özelliği (CfgMgr32) | `Readers/BluetoothHfpReader.cs` |
| PS4 kolu (orijinal ya da kendini DS4 olarak tanıtan klon), USB ve Bluetooth | HID giriş raporundaki status baytı | `Readers/DualShock4Reader.cs` |
| Logitech LIGHTSPEED / Unifying / Bolt, ör. G305 | HID++ 2.0 (0x1000 / 0x1001 / 0x1004) | `Readers/LogitechHidppReader.cs` |

Yeni bir cihaz türü eklemek için `IBatteryReader` arayüzünü uygulayıp `DeviceMonitor.CreateReaders()` listesine eklemek yeterli.

## Gereksinimler

- Windows 10 / 11 (x64)
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (Windows 11'de hazır gelir)
- Derlemek için [.NET 9 SDK](https://dotnet.microsoft.com/download)

## Derleme ve çalıştırma

```
git clone https://github.com/lutezzi/battery-tracker.git
cd battery-tracker
dotnet publish -c Release -o dist
dist\BatteryTracker.exe
```

`dist\BatteryTracker.exe` tek dosyadır ve .NET kurulumu gerektirmez; klasörü istediğin yere taşıyabilirsin.

Geliştirme komutları:

```
dotnet build                           # Debug derleme
BatteryTracker.exe --dump              # tek seferlik okuma, sonucu yazdırır
BatteryTracker.exe --screenshot x.png  # arayüzün ekran görüntüsünü alır ve kapanır
BatteryTracker.exe --minimized         # tepside başlar
```

## Kullanım

- Pencereyi kapatınca uygulama tepsiye küçülür. Tamamen kapatmak için tepsi ikonu → sağ tık → **Çıkış**.
- Ayarlar (dişli): düşük pil eşiği, Windows ile başlat, Models klasörü.
- Log ve ayarlar `%LOCALAPPDATA%\lutezzi-BatteryTracker\` klasöründe tutulur.

## 3D modeller

Repo 3D model içermez; model yokken uygulama basit yer tutucu şekiller çizer. Kendi modellerini eklemek için exe'nin yanındaki `Models` klasörüne `.glb` dosyaları koy. Uygulama açıkken bile anında yüklenir.

| Dosya adı | Cihaz |
|---|---|
| `g305.glb` | Logitech G305 |
| `jbl-tune510bt.glb` | JBL Tune 510BT |
| `ps4-controller.glb` | PS4 kolu |
| `mouse.glb`, `headset.glb`, `controller.glb` | tür geneli yedekler |

Model yan ya da ters duruyorsa aynı adla bir `.json` ekle (ör. `g305.json`):

```json
{ "rotateX": -90, "rotateY": 0, "rotateZ": 0, "scale": 1.0 }
```

## Proje yapısı

```
Program.cs      giriş noktası, komut satırı modları
Core/           cihaz izleme, ayarlar, log, model kütüphanesi
Readers/        cihaz türüne göre pil okuyucuları
UI/             tepsi ikonu ve WebView2 penceresi
wwwroot/        arayüz (HTML/CSS + Three.js), exe'ye gömülür
```

## Bilinen sınırlamalar

- PS4 kolu pili 10'luk kaba kademelerle bildirir, bu yüzden yüzde yaklaşıktır (`~` ile gösterilir). Kablo takıp çıkarırken oluşan tek kademelik zıplamalar filtrelenir.
- Bluetooth'ta kol kısa modda ise uygulama onu geniş moda geçirir (Steam ve DS4Windows da aynısını yapar). Bazı eski DirectInput oyunları bu modda kolu görmeyebilir; kolu kapatıp açmak eski moda döndürür.
- Aynı anda iki PS4 kolu bağlanırsa tek satırda görünür.
- Pil bilgisi yayınlamayan Bluetooth cihazların pili okunamaz.

## Lisans

[MIT](LICENSE)

Üçüncü taraf bileşenler: [Three.js](https://threejs.org/) (MIT, `wwwroot/lib/` altında), [HidSharp](https://www.zer7.com/software/hidsharp) (Apache 2.0), [Microsoft WebView2](https://developer.microsoft.com/microsoft-edge/webview2/).

Bu proje Sony, Logitech ya da JBL ile bağlantılı değildir; ürün adları sahiplerinin ticari markalarıdır.
