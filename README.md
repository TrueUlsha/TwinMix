# TwinMix

A lightweight voice and app mixer for Windows. It sits in the tray and gives you:

- **Mic filters** – 10-band EQ, noise suppression, impact reduction, noise gate, compressor and boost, with presets.
- **Channels for your apps** – drag apps into Game, Chat, Media or Aux and set each channel's volume for you and for your stream separately. TwinMix remembers each app by where its `.exe` lives, so two apps with the same name never get mixed up, and app updates (like Discord's) keep their channel. Apps only show while they're open.
- **ChatMix** – one slider between game and chat.
- **Stream mix** (optional) – a separate mix of your voice and chosen apps, sent to a virtual device for OBS or similar. Don't stream? Set it to **Off** and everything else works the same.
- **Shortcuts** – global hotkeys for your volume and the stream volume.
- **Start with Windows** – one switch, in the window or the tray menu.

It uses about 1–2% of one CPU core, and does nothing extra while the window is hidden.

## Requirements

- Windows 10 (version 2004) or Windows 11, 64-bit
- .NET Framework 4.8 (already part of Windows)
- For voice chat: [VB-Audio Virtual Cable](https://vb-audio.com/Cable/) (free). TwinMix sends your filtered mic into **CABLE Input**; in Discord or your game, choose **CABLE Output** as your microphone.

## Install

Download `TwinMix Voice.exe` from the [Releases](../../releases) page and run it. No installer needed. Your settings are saved in `%APPDATA%\TwinMix\voice.xml`.

Windows may warn about an unknown publisher, because the app isn't code-signed.

## Build it yourself

No tools to install: it uses the C# compiler that comes with Windows.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

## License

MIT. See [LICENSE](LICENSE).
