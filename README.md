<div align="center">

[English](Docs/README-en.md) | [中文](README.md)

</div>

<p align="center">
  <img alt="Sampan Music 飞舟图标" width="128" align="center" src="/Docs/Images/Icon.png">
</p>

<h1 align="center">
  Sampan Music 飞舟
</h1>

<p align="center">
面向日常聆听的本地与在线音乐播放器，提供简单预设和可选的进阶声音调节
</p>

<p align="center">
  当前桌面验证版为 Windows x64 便携版；请双击完整发布目录中的 `SampanMusic.exe`。
</p>

---

## ✨ 主要功能

- 🎵 **全格式音频播放** - 支持 MP3、FLAC、OPUS、OGG 等 20+ 种音频格式，本地与在线音乐无缝切换
- 🌐 **在线音乐搜索** - 集成在线音乐 API，支持在线搜索、播放歌曲、专辑、歌单及艺术家
- 🗂️ **智能音乐管理** - 按艺术家、专辑、歌单多维度分类，支持 M3U8 播放列表导入导出
- 📝 **沉浸歌词体验** - 内嵌与灵动词岛双模式歌词显示，支持字体字号自定义
- 🎛️ **声音工作室** - 十段均衡器、古风 / Pop / 蓝调 / R&B 等 12 种风格预设、个人 EQ 预设、响度归一化、自动峰值余量、DJ 速度与音高、空间混响
- 🎨 **精致视觉设计** - 多种云母、亚克力材质主题，封面取色动态背景，Q弹动效，优雅现代的界面
- 🔄 **系统深度整合** - 系统媒体传输控制（SMTC）支持，文件关联启动，通知推送
- 📋 **灵活队列管理** - 随机播放、单曲循环、列表循环，支持播放队列自由编辑

声音工作室从 **设置 → 声音工作室** 打开。第一次使用可先选一个风格，再按需启用均衡器；个人 EQ 预设会保存在本机。详见[声音工作室快速上手](Docs/声音工作室快速上手.md)。当前播放器提供单曲播放链路上的 DJ 速度、音高与效果调节；双 Deck 混音、节拍网格、耳机 Cue 和交叉推子尚未交付。

## 📥 下载安装

| 方式               | 链接                                                                                         | 说明               |
| ------------------ | -------------------------------------------------------------------------------------------- | ------------------ |
| **当前验证版**     | 使用完整的 x64 便携版发布目录，双击其中的 `SampanMusic.exe` | 便携版，双击启动 |
| **Github Release** | [下载](https://github.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer/releases) | 手动下载安装包     |
| **123 云盘**       | [下载](https://www.123865.com/s/yvXSVv-j2mFd)                                                | 国内镜像源         |

下方上游 GitHub / 云盘链接保留作历史资料，不包含本轮飞舟便携版交付。未签名 MSIX 仅是构建产物，不代表已经安装或升级。便携版请保留整个目录；本机桌面入口及验证结果见[交付记录](Docs/continuation-verification.md)。

### 选择合适的版本

- **x64** - 适用于 64 位系统（推荐，大多数用户）
- **ARM64** - 适用于 ARM 64 位系统（如 MateBook E Go）
- **x86** - 适用于 32 位系统（较少使用）

### 系统要求

Windows 10 2004 及以上

## ❓ 问题与解决方案

- **安装后应用打不开**：请尝试重启电脑。若问题依旧，请卸载并重新安装。如仍无法解决，欢迎提交 [Issue](https://github.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer/issues)。
- **打开时提示文件系统错误 (12007)**：请确保网络连接正常，卸载后重新安装即可。
- **应用频繁崩溃或无法启动**：请提交 [Issue](https://github.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer/issues) 。也可以加入 [QQ群](https://qm.qq.com/q/fwxkEjwlDa) 下载“未裁剪版本”进行尝试。
- **界面没有毛玻璃/透明效果**：
  1. 请在系统设置中开启： **个性化 > 颜色 > 透明效果**，并关闭系统的“省电模式”，随后重启播放器。
  2. 在播放器设置中，将“窗口材质”更改为 **云深不知处、金鳞台或彩衣镇**，并适当调低不透明度。
- **调整系统设置或安装字体后未生效**：请尝试重启播放器。
- **歌词字体调整后，桌面歌词字体未改变**：请关闭并重新开启桌面歌词。
- **歌词全屏模式下鼠标自动隐藏失效**：请关闭桌面歌词。
- **点击歌曲前的复选框没有反应**：批量选择歌曲功能暂未实现，是正常现象。

## 📢 社区与推荐

- **交流群** - [QQ群](https://qm.qq.com/q/fwxkEjwlDa) (548076820)

- **小众软件 APPINN 推荐** - [查看文章](https://www.appinn.com/the-untamed-music-player/)

- **AI 问答** - [![DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer) [![Zread](https://img.shields.io/badge/Ask_Zread-_.svg?style=flat&color=00b0aa&labelColor=000000&logo=data%3Aimage%2Fsvg%2Bxml%3Bbase64%2CPHN2ZyB3aWR0aD0iMTYiIGhlaWdodD0iMTYiIHZpZXdCb3g9IjAgMCAxNiAxNiIgZmlsbD0ibm9uZSIgeG1sbnM9Imh0dHA6Ly93d3cudzMub3JnLzIwMDAvc3ZnIj4KPHBhdGggZD0iTTQuOTYxNTYgMS42MDAxSDIuMjQxNTZDMS44ODgxIDEuNjAwMSAxLjYwMTU2IDEuODg2NjQgMS42MDE1NiAyLjI0MDFWNC45NjAxQzEuNjAxNTYgNS4zMTM1NiAxLjg4ODEgNS42MDAxIDIuMjQxNTYgNS42MDAxSDQuOTYxNTZDNS4zMTUwMiA1LjYwMDEgNS42MDE1NiA1LjMxMzU2IDUuNjAxNTYgNC45NjAxVjIuMjQwMUM1LjYwMTU2IDEuODg2NjQgNS4zMTUwMiAxLjYwMDEgNC45NjE1NiAxLjYwMDFaIiBmaWxsPSIjZmZmIi8%2BCjxwYXRoIGQ9Ik00Ljk2MTU2IDEwLjM5OTlIMi4yNDE1NkMxLjg4ODEgMTAuMzk5OSAxLjYwMTU2IDEwLjY4NjQgMS42MDE1NiAxMS4wMzk5VjEzLjc1OTlDMS42MDE1NiAxNC4xMTM0IDEuODg4MSAxNC4zOTk5IDIuMjQxNTYgMTQuMzk5OUg0Ljk2MTU2QzUuMzE1MDIgMTQuMzk5OSA1LjYwMTU2IDE0LjExMzQgNS42MDE1NiAxMy43NTk5VjExLjAzOTlDNS42MDE1NiAxMC42ODY0IDUuMzE1MDIgMTAuMzk5OSA0Ljk2MTU2IDEwLjM5OTlaIiBmaWxsPSIjZmZmIi8%2BCjxwYXRoIGQ9Ik0xMy43NTg0IDEuNjAwMUgxMS4wMzg0QzEwLjY4NSAxLjYwMDEgMTAuMzk4NCAxLjg4NjY0IDEwLjM5ODQgMi4yNDAxVjQuOTYwMUMxMC4zOTg0IDUuMzEzNTYgMTAuNjg1IDUuNjAwMSAxMS4wMzg0IDUuNjAwMUgxMy43NTk5QzE0LjExMTkgNS42MDAxIDE0LjM5ODQgNS4zMTM1NiAxNC4zOTg0IDQuOTYwMVYyLjI0MDFDMTQuMzk4NCAxLjg4NjY0IDE0LjExMTkgMS42MDAxIDEzLjc1ODQgMS42MDAxWiIgZmlsbD0iI2ZmZiIvPgo8cGF0aCBkPSJNNCAxMkwxMiA0TDQgMTJaIiBmaWxsPSIjZmZmIi8%2BCjxwYXRoIGQ9Ik00IDEyTDEyIDQiIHN0cm9rZT0iI2ZmZiIgc3Ryb2tlLXdpZHRoPSIxLjUiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIvPgo8L3N2Zz4K&logoColor=ffffff)](https://zread.ai/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer)


<div align="center">

| 预览截图                              |
| ------------------------------------- |

</div>

## 🤝 参与贡献

我们欢迎任何形式的贡献！如果您有以下需求，欢迎提交：

- 🐛 **报告 Bug** - 发现问题？请提交 Issue
- 💡 **功能建议** - 有好的想法？请打开 Discussion
- 🔧 **代码贡献** - 改进代码？提交 Pull Request

详细的[贡献指南](https://github.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer?tab=contributing-ov-file)
请参考我们的项目页面。

## 🌍 翻译

我们欢迎社区的翻译贡献！如果您希望帮助翻译或校对，请提交 Pull Request。

当前翻译状态：

| 语言                            | 语言代码 | 已翻译 | 已校对 | 贡献者          |
| :------------------------------ | :------: | :----: | :----: | :-------------- |
| 阿拉伯语 (العربية)              |    ar    |   ✅   |   -    | 机器翻译        |
| 孟加拉语 (বাংলা)                |    bn    |   ✅   |   -    | 机器翻译        |
| 德语 (Deutsch)                  |    de    |   ✅   |   -    | 机器翻译        |
| 英语 (English)                  |    en    |   ✅   |   ✅   | LanZhan-Harmony |
| 西班牙语 (Español)              |    es    |   ✅   |   -    | 机器翻译        |
| 法语 (Français)                 |    fr    |   ✅   |   -    | 机器翻译        |
| 印地语 (हिन्दी)                 |    hi    |   ✅   |   -    | 机器翻译        |
| 印度尼西亚语 (Bahasa Indonesia) |    id    |   ✅   |   -    | 机器翻译        |
| 日语 (日本語)                   |    ja    |   ✅   |   -    | 机器翻译        |
| 韩语 (한국어)                   |    ko    |   ✅   |   -    | 机器翻译        |
| 葡萄牙语 (Português)            |    pt    |   ✅   |   -    | 机器翻译        |
| 俄语 (Русский)                  |    ru    |   ✅   |   -    | 机器翻译        |
| 简体中文                        | zh-Hans  |   ✅   |   ✅   | LanZhan-Harmony |
| 繁体中文 (繁體中文)             | zh-Hant  |   ✅   |   -    | 机器翻译        |

## ⭐ Star 历史趋势

<a href="https://www.star-history.com/?repos=LanZhan-Harmony%2FWindowsMusicPlayer-TheUntamedMusicPlayer&type=date&legend=bottom-right">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer&type=date&theme=dark&legend=top-left" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer&type=date&legend=top-left" />
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer&type=date&legend=top-left" />
 </picture>
</a>

## 🙏 致谢

特别感谢以下开源项目和开发者的支持和灵感：

- [离幻 UWP 音乐播放器](https://github.com/DenryDu/Disenchant-Music-Player)
- [C# 版网易云音乐 API](https://github.com/wwh1004/NeteaseCloudMusicApi)
- [ScreenBox](https://github.com/huynhsontung/Screenbox)
- [Character-Map-UWP](https://github.com/character-map-uwp/Character-Map-UWP)

## 📚 项目依赖

本项目使用的所有依赖库和引用详情，请访问[项目依赖页面](https://github.com/LanZhan-Harmony/WindowsMusicPlayer-TheUntamedMusicPlayer/network/dependencies)。
