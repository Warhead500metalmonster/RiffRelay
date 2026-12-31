# RiffRelay

**English** | [Türkçe](README.tr.md)

**A Windows companion app for the Sonicake Pocket Master.**

RiffRelay plays the guitar coming from the Pocket Master's USB audio through your headphones, live. Share its window with sound on Discord and your friends hear you too. Windows 10 (2004) or later.

![RiffRelay](docs/screenshot.png)

## Install

1. Open the [latest release](https://github.com/Warhead500metalmonster/RiffRelay/releases/latest).
2. Download and run **RiffRelay-win-Setup.exe**.
3. If Windows says it "protected your PC", choose **More info → Run anyway**. The warning appears because the app isn't signed with a paid certificate.

New versions download by themselves and install when you close the app.

## What it does

- Finds and selects the Sonicake Pocket Master as soon as you plug it in (you can pick other USB audio inputs from the list)
- Low-latency live monitoring (WASAPI shared mode, IAudioClient3) with clock drift correction
- Mixer with a fader, level meter and mute for guitar, loop, song and rhythm
- Drum patterns (rock, blues, metal, punk, funk, ballad, half-time) and a metronome
- Looper that locks to the rhythm: it starts on the bar, closes on the bar, and takes as many layers as you like
- Tuner (Standard, Drop D, Drop C, Open G, DADGAD and more)
- Play along with a song: slow it down without changing pitch, repeat a section, and let the speed trainer bring you back up to tempo
- Record just the guitar or everything you hear as 24-bit WAV, and turn it into MP3
- Waits if the USB cable comes out and carries on when it's back
- English and Turkish

## Development

```powershell
dotnet run --project src/RiffRelay -- --profile dev --demo
dotnet test tests/RiffRelay.Tests
```

Pushing a tag like `v1.2.3` builds and publishes a new release with GitHub Actions. Release notes come from `RELEASE_NOTES.md`.

## Legal

- **License.** RiffRelay is under the [MIT License](LICENSE). It comes without any warranty. The open-source packages in it are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **Trademarks.** RiffRelay is an independent, unofficial project. It is not affiliated with or endorsed by Sonicake or Discord. Their names are trademarks of their owners and are used only to say what the app works with.
- **Privacy.** No analytics, ads or tracking. Your sound is processed on your PC, and RiffRelay doesn't send it anywhere; what you share on Discord goes through Discord. The installed app asks GitHub for new versions, and GitHub sees your IP address like any website. Settings and a small log stay in `%APPDATA%\RiffRelay`, recordings in your Music folder.
- **Songs and recordings.** Make sure you have the right to use and share the music you play along with.
