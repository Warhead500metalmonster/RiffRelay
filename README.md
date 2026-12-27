# RiffRelay

**Sonicake Pocket Master için Windows uygulaması.**

Pocket Master'dan USB ile gelen gitarı kulaklığına canlı verir; Discord'da pencereyi sesli paylaştığında arkadaşların da duyar. Windows 10 (2004) ve üstü.

![RiffRelay](docs/screenshot.png)

## Kurulum

1. [Son sürüm sayfasını](https://github.com/Warhead500metalmonster/RiffRelay/releases/latest) aç.
2. **RiffRelay-win-Setup.exe** dosyasını indir ve çalıştır.
3. Windows "bilgisayarınızı korudu" derse **Ek bilgi → Yine de çalıştır** seç. Uygulama ücretli bir sertifikayla imzalanmadığı için bu uyarı çıkar.

Sonraki sürümler kendiliğinden iner ve uygulamayı kapatınca kurulur.

## Neler yapar?

- Düşük gecikmeli canlı dinleme (WASAPI paylaşımlı mod, IAudioClient3), saat farkı düzeltmesi
- Sonicake Pocket Master'ı takar takmaz tanır ve seçer (başka USB ses girişleri de listeden seçilebilir)
- Mikser: gitar, döngü, eşlik ve metronom için ayrı ses, seviye göstergesi ve sessiz düğmesi
- Looper: riffini döngüye al, üstüne kat kat çal
- Akort aleti (Standart, Drop D, Drop C, Open G, DADGAD…), metronom
- Şarkıya eşlik: tonu bozmadan yavaşlatma, A-B tekrar
- Yalnızca gitarı ya da çalan her şeyi WAV olarak kaydetme, uygulama içinde dinleme, MP3'e çevirme
- USB çıkınca bekler, geri takılınca devam eder

## In English

RiffRelay is a Windows companion app for the **Sonicake Pocket Master**. It plays the guitar coming from its USB audio through your headphones with low latency, from a normal window, so Discord can capture it when you share that window with sound. The interface is in Turkish.

> RiffRelay bağımsız bir projedir; Sonicake ile resmî bir bağı yoktur. / Unofficial project, not affiliated with Sonicake.

## Geliştirme

```powershell
dotnet run --project src/RiffRelay -- --profile dev --demo
dotnet test tests/RiffRelay.Tests
```

`v1.2.3` biçiminde bir etiket göndermek GitHub Actions'ta yeni sürümü derleyip yayınlar. Sürüm notları `RELEASE_NOTES.md` dosyasından alınır.
