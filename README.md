# PhoneMirror - 手机投屏到电脑

把 iPhone 无线投屏到 Windows 电脑的桌面程序。电脑伪装成一台 "Apple TV"（实现 AirPlay 2 接收端协议），iPhone 在 **控制中心 → 屏幕镜像** 里直接就能看到电脑，无需在手机上安装任何 App。

![icon](icon/app-256.png)

## 功能

- **实时画面镜像**：低延迟 H.264 解码渲染，竖屏/横屏自适应窗口
- **音频转发**：AAC-ELD 镜像音频解码播放（Windows 自带 OCR + FFmpeg）
- **自动旋转**：竖屏锁定下播放横屏视频时，通过 OCR 方向投票算法自动转正画面（也可按 `R` 手动旋转，设置一次永久记住）
- **全屏 / 截图**：`F11` 或双击全屏；一键截图保存到 `图片\PhoneMirror`
- **稳定重连**：会话生命周期管理，断开重连不再失效

## 使用方法

1. 手机与电脑连接**同一 WiFi**
2. 运行 `PhoneMirror.exe`（首次运行允许防火墙，放行 TCP 5000/7000、UDP 5353/7002/7003）
3. iPhone 控制中心 → **屏幕镜像** → 选择电脑名

快捷键：`F11` 全屏 / `R` 旋转 / `Esc` 退出全屏 / 双击画面全屏

## 从源码构建

### 前置要求

- Windows 10/11 x64
- .NET 8 SDK
- FFmpeg 共享库（解码运行时，不随仓库分发）

### 获取 FFmpeg 运行时

在仓库根目录创建 `libs/ffmpeg/`，放入以下 4 个 DLL（来自 [BtbN FFmpeg Builds](https://github.com/BtbN/FFmpeg-Builds/releases) 的 `ffmpeg-n8.1-*-win64-gpl-shared-8.1.zip` 的 `bin` 目录）：

```
libs/ffmpeg/
├── avcodec-62.dll
├── avutil-60.dll
├── swresample-6.dll
└── swscale-9.dll
```

### 构建

```powershell
# 调试运行
dotnet run --project src\PhoneMirror.App

# 发布单文件（自包含 .NET 运行时）
dotnet publish src\PhoneMirror.App -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o dist
# 发布后把 libs\ffmpeg 的 4 个 DLL 复制到 dist\ffmpeg\
```

## 项目结构

```
src/
├── PhoneMirror.Core/    AirPlay 2 协议核心（mDNS 广播、RTSP、配对加密、
│                        FairPlay 应答、镜像流 AES-CTR 解密、RAOP 音频接收）
├── PhoneMirror.Media/   FFmpeg 解码器（H.264 → BGRA、AAC-ELD/ALAC → PCM）、
│                        WASAPI 音频播放
└── PhoneMirror.App/     WPF 界面、OCR 旋转检测、窗口自适应
tools/                   协议调试工具（ASC 配置测试、离线解码矩阵）
icon/                    图标资源与生成脚本
```

## 技术原理

电脑通过 mDNS 广播 `_airplay._tcp` / `_raop._tcp` 服务伪装成 AppleTV5,3。iPhone 发起连接后，依次完成 Ed25519/X25519 配对验证、FairPlay 握手、RTSP SETUP 会话协商，随后 iPhone 通过 TCP(7000) 发送 AES-CTR 加密的 H.264 裸流，通过 UDP(7002/7003) 发送 AES-CBC 加密的 AAC-ELD 音频帧，接收端解密解码后渲染/播放。

协议核心移植自 [SteeBono/airplayreceiver](https://github.com/SteeBono/airplayreceiver)（MIT），在本项目中的改进包括：.NET 8 迁移、X25519 换用 BouncyCastle、FFmpeg 替代原生 AAC/ALAC 依赖、音频缓冲/重连生命周期修复、OCR 自动旋转等。

## 许可证

[MIT](LICENSE)（包含对 Stefano Bono 原始实现的署名）
