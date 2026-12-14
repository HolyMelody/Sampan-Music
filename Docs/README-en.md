<div align="center">

[English](README-en.md) | [中文](../README.md)

</div>

<p align="center">
  <img alt="Sampan Music Feizhou icon" width="128" align="center" src="Images/Icon.png">
</p>

<h1 align="center">
  Sampan Music Feizhou
</h1>

<p align="center">
A local and online music player for everyday listening, with simple presets and optional advanced sound controls
</p>

<p align="center">
  The currently verified desktop build is a Windows x64 portable release. Double-click `SampanMusic.exe` inside its complete publish folder.
</p>

---

## ✨ Key Features

- 🎵 **Universal Audio Format Support** - Supports 20+ audio formats including MP3, FLAC, OPUS, OGG, and more with
  seamless switching between local and online music
- 🌐 **Online Music Search (Only supported in Chinese mainland)** - Integrated online music API supporting search,
  playback of songs, albums, playlists, and artists
- 🗂️ **Intelligent Music Management** - Multi-dimensional classification by artist, album, and playlist with M3U8
  playlist import/export support
- 📝 **Immersive Lyrics Experience** - Dual-mode lyrics display with embedded and floating options, supporting custom
  fonts
- 🎛️ **Sound Studio** - Ten-band EQ, 12 tone presets including GuFeng, Pop, Blues and R&B, personal EQ presets, loudness normalization, automatic headroom, DJ tempo and pitch, and room reverb
- 🎨 **Exquisite Visual Design** - Multiple Mica/Acrylic material themes, cover-based dynamic backgrounds, bouncy animation, elegant and
  modern interface
- 🔄 **Deep System Integration** - System Media Transport Control (SMTC) support, file association launch, and
  notification push
- 📋 **Flexible Queue Management** - Shuffle, single song repeat, playlist loop, and free queue editing

Open Sound Studio from **Settings → Sound Studio**. Start with a tone preset and enable the equalizer as needed; personal EQ presets are saved locally. See the [Sound Studio quick start](声音工作室快速上手.md). The current player offers tempo, pitch, and effects on one playback chain. Dual-deck mixing, beat grids, headphone cueing, and a crossfader have not shipped.

## 📥 Download & Installation

| Method              | Link                                                                                             | Notes                         |
| ------------------- | ------------------------------------------------------------------------------------------------ | ----------------------------- |
| **Verified build**  | Use the complete x64 portable publish folder and double-click `SampanMusic.exe` | Portable, direct launch |
| **GitHub Release**  | [Download](https://github.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer/releases) | Manual installation           |
| **123 Cloud Drive** | [Download](https://www.123865.com/s/yvXSVv-j2mFd)                                                | Mirror source for China users |

The upstream GitHub and cloud links are historical references and do not contain this local Sampan portable delivery. An unsigned MSIX is a build artifact, not an installed upgrade. Keep the complete portable folder; see the [delivery verification record](continuation-verification.md) for the verified desktop entry.

### Choose the Right Version

- **x64** - For 64-bit systems (Recommended for most users)
- **ARM64** - For ARM 64-bit systems (e.g., MateBook E Go)
- **x86** - For 32-bit systems (Less common)

### System Requirements

Windows 10 2004 or later

## ❓ Troubleshooting

- **App fails to open after installation**: Try restarting your computer. If the issue persists, uninstall and reinstall the app. If it still doesn't work, please submit an [Issue](https://github.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer/issues).
- **File System Error (12007) on launch**: Ensure you are connected to the internet, then uninstall and reinstall the app.
- **App crashes on startup or frequently**: Please submit an [Issue](https://github.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer/issues).
- **Acrylic effects not showing**:
  1. Go to Windows **Settings > Personalization > Colors** and turn on **Transparency effects**. Disable "Battery saver" mode and restart the player.
  2. In the player's settings, set "Window Material" to **Desktop Acrylic, Acrylic Base or Acrylic Thin**, and lower the opacity.
- **System settings or new fonts not taking effect**: Please restart the player.
- **Lyric font changed but Dynamic Lyrics island remains the same**: Toggle the Desktop Lyric (close and reopen).
- **Mouse cursor auto-hide fails in full-screen lyrics mode**: Disable the Desktop Lyric.
- **Clicking the checkbox before a song does not respond**: The batch selection feature is not yet implemented. This is currently expected behavior.

## 📱 Application Interface

<div align="center">

| Preview Screenshots               |
| --------------------------------- |
| ![Preview 1](Images/Preview1.png) |
| ![Preview 2](Images/Preview2.png) |
| ![Preview 3](Images/Preview3.png) |
| ![Preview 4](Images/Preview4.png) |
| ![Preview 5](Images/Preview5.png) |
| ![Preview 6](Images/Preview6.png) |
| ![Preview 7](Images/Preview7.png) |
| ![Preview 8](Images/Preview8.png) |

</div>

## 🤝 Contributing

We welcome any form of contribution! If you have the following needs, feel free to submit:

- 🐛 **Report Bugs** - Found an issue? Please submit an Issue
- 💡 **Feature Suggestions** - Have a great idea? Open a Discussion
- 🔧 **Code Contributions** - Improve the code? Submit a Pull Request

For
detailed [contribution guidelines](https://github.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer?tab=contributing-ov-file),
please refer to our project page.

## 🌍 Translation

We welcome community translation contributions! If you wish to help with translation or proofreading, please submit a Pull Request.

Current translation status:

| Language                       | Language Code | Translated | Proofread | Contributor         |
| :----------------------------- | :-----------: | :--------: | :-------: | :------------------ |
| Arabic (العربية)               |      ar       |     ✅     |     -     | Machine Translation |
| Bengali (বাংলা)                |      bn       |     ✅     |     -     | Machine Translation |
| German (Deutsch)               |      de       |     ✅     |     -     | Machine Translation |
| English                        |      en       |     ✅     |    ✅     | LanZhan-Harmony     |
| Spanish (Español)              |      es       |     ✅     |     -     | Machine Translation |
| French (Français)              |      fr       |     ✅     |     -     | Machine Translation |
| Hindi (हिन्दी)                 |      hi       |     ✅     |     -     | Machine Translation |
| Indonesian (Bahasa Indonesia)  |      id       |     ✅     |     -     | Machine Translation |
| Japanese (日本語)              |      ja       |     ✅     |     -     | Machine Translation |
| Korean (한국어)                |      ko       |     ✅     |     -     | Machine Translation |
| Portuguese (Português)         |      pt       |     ✅     |     -     | Machine Translation |
| Russian (Русский)              |      ru       |     ✅     |     -     | Machine Translation |
| Simplified Chinese (简体中文)  |    zh-Hans    |     ✅     |    ✅     | LanZhan-Harmony     |
| Traditional Chinese (繁體中文) |    zh-Hant    |     ✅     |     -     | Machine Translation |

## ⭐ Star History

<a href="https://www.star-history.com/?repos=LanZhan-Harmony%2FWindowsMusicPlayer-TheUntamedMusicPlayer&type=date&legend=bottom-right">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer&type=date&theme=dark&legend=top-left" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer&type=date&legend=top-left" />
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer&type=date&legend=top-left" />
 </picture>
</a>

## 🙏 Acknowledgments

Special thanks to the following open-source projects and developers for their support and inspiration:

- [Disenchant UWP Music Player](https://github.com/DenryDu/Disenchant-Music-Player)
- [C# Netease Cloud Music API](https://github.com/wwh1004/NeteaseCloudMusicApi)
- [ScreenBox](https://github.com/huynhsontung/Screenbox)
- [Character-Map-UWP](https://github.com/character-map-uwp/Character-Map-UWP)

## 📚 Project Dependencies

For detailed information about all dependencies and libraries used in this project, please
visit [project dependencies page](https://github.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer/network/dependencies).
