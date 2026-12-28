# RiffRelay

[English](README.md) | **Türkçe**

**Sonicake Pocket Master için Windows uygulaması.**

Pocket Master'dan USB ile gelen gitarı kulaklığına canlı verir; Discord'da pencereyi sesli paylaştığında arkadaşların da duyar. Windows 10 (2004) ve üstü.

![RiffRelay](docs/screenshot.png)

## Kurulum

1. [Son sürüm sayfasını](https://github.com/Warhead500metalmonster/RiffRelay/releases/latest) aç.
2. **RiffRelay-win-Setup.exe** dosyasını indir ve çalıştır.
3. Windows "bilgisayarınızı korudu" derse **Ek bilgi → Yine de çalıştır** seç. Uygulama ücretli bir sertifikayla imzalanmadığı için bu uyarı çıkar.

Sonraki sürümler kendiliğinden iner ve uygulamayı kapatınca kurulur.

## Neler yapar?

- Sonicake Pocket Master'ı takar takmaz tanır ve seçer (başka USB ses girişleri de listeden seçilebilir)
- Düşük gecikmeli canlı dinleme (WASAPI paylaşımlı mod, IAudioClient3), saat farkı düzeltmesi
- Mikser: gitar, döngü, şarkı ve ritim için ayrı ses, seviye göstergesi ve sessiz düğmesi
- Davul ritimleri (rock, blues, metal, punk, funk, balad, yarım tempo) ve metronom
- Ritme oturan looper: ölçü başında başlar, tam ölçüde kapanır, üstüne kat kat çalınır
- Akort aleti (Standart, Drop D, Drop C, Open G, DADGAD…)
- Şarkıya eşlik: tonu bozmadan yavaşlatma, A-B tekrar, tekrar ettikçe hızlanan hız çalışması
- Yalnızca gitarı ya da çalan her şeyi WAV olarak kaydetme, MP3'e çevirme
- USB çıkınca bekler, geri takılınca devam eder
- Türkçe ve İngilizce

> RiffRelay bağımsız bir projedir; Sonicake ile resmî bir bağı yoktur.

## Geliştirme

```powershell
dotnet run --project src/RiffRelay -- --profile dev --demo
dotnet test tests/RiffRelay.Tests
```

`v1.2.3` biçiminde bir etiket göndermek GitHub Actions'ta yeni sürümü derleyip yayınlar. Sürüm notları `RELEASE_NOTES.md` dosyasından alınır.
