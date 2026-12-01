# Antigravity Desktop Beautify

面向 Windows 版 **Google Antigravity 桌面端（`Antigravity.exe`）** 的无侵入美化与控制伴侣。基于原生 C#、Win32 DWM 与 Microsoft Edge WebView2 实现，**不修改原客户端任何安装文件**，支持随软件同启同退、点击完全穿透。

---

## 致谢与灵感来源 (Credits & Inspiration)

本项目的核心视觉设计、开屏方案与交互体验受到了以下两位开源作者的极大启发与帮助，特此致谢：

1. **[@wynneceles](https://github.com/wynneceles) — [`wynneceles/ai-boot-animations`](https://github.com/wynneceles/ai-boot-animations)**
   - 提供了非侵入式桌面端开屏动画 + 半透明循环背景覆盖层的整体思路。
   - 本项目默认使用的 Antigravity 双剑少女开屏动画素材（`intro.mp4`、`loop.mp4`）由 `setup.ps1` 直接从原仓库拉取，**未内置于本仓库提交历史**，素材版权与授权遵循原仓库 **[CC BY-NC-ND 4.0](https://creativecommons.org/licenses/by-nc-nd/4.0/)** 协议（仅供个人学习与非商业使用）。
2. **[@RMvdesi](https://github.com/RMvdesi) — [`RMvdesi/obsidian-prism`](https://github.com/RMvdesi/obsidian-prism)**
   - 提供了右侧 **512K 上下文液态发光试管**、System / Conversation / Tools 拆分视图、5h 模型配额池以及 **星空 / 液态银推理等级滑块** 的视觉与交互灵感。

---

## 核心功能

### 1. 无侵入开启动画与半透明背景层
- **零侵入点击穿透**：采用 `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE` 与 Win32 Owner Z-Order（`GWLP_HWNDPARENT`），自动跟随 Antigravity 窗口移动、缩放、最大化（自动裁齐 `WorkingArea` 并切换直角/圆角）和最小化暂停。
- **开启动画增强**：默认加载 `wynneceles/ai-boot-animations` 官方 Antigravity 开屏动画，支持 **`1.0x ~ 3.0x` 多档倍速播放**、**点击屏幕或按 `Esc` 即刻跳过**，以及静音 / 音量独立控制。

### 2. Obsidian Prism 风格控制舱（右侧超薄边缘胶囊）
- **平时近乎零遮挡**：收起时仅在 Antigravity 右侧边缘保留一个 `58×136` 的 **512K 液态迷你试管胶囊**，不遮挡侧边栏、聊天流和输入框。
- **512K 液态发光试管 & 配额面板**：展示动态波纹液面与刻度（`-384k / -256k / -128k`），读取本机活跃会话估算 `System / Conversation / Tools` 上下文分布、5h 模型配额池及本地临时缓存安全清理。
- **推理等级滑块（`Auto / Low / Medium / High / Extra`）**：`Auto` 呈现液态银金属棱镜光泽，`Low ~ Extra` 呈现纯 CSS GPU 合成的宇宙紫星空闪烁星尘轨道。

### 3. 内置 Wallpaper Engine（小红车）已订阅壁纸库
- **精准按当前 Steam 账号过滤**：自动读取 Windows 注册表 `SteamPath`、`ActiveUser`（及 `loginusers.vdf`）与 `steamapps/workshop/appworkshop_431960.acf`，精准仅展示当前登录 Steam 账号订阅的壁纸，不混入本机其他账号残留缓存。
- **与系统桌面完全解绑**：在内置画廊点选任意壁纸均**独立渲染于 Antigravity 内，绝不改动你的 Windows 桌面壁纸**；同时保留可选的「跟随桌面」模式（通过 Windows `DwmRegisterThumbnail` 4K 60fps 透视镜像当前桌面）。
- **4K 视频 + `scene.pkg` 原纹理直解**：
  - 视频壁纸直接通过本地 `127.0.0.1` HTTP `206 Range` 流硬解播放。
  - Scene 场景包内置纯 C# 零依赖 **[`ScenePkgExtractor`](src/ScenePkgExtractor.cs)**，直接解码 `scene.pkg`（`TEXB0001~0004`、JPEG/PNG、LZ4 块解压、RGBA8888 / DXT1 / DXT3 / DXT5）提取 **2K 高清原背景图**并叠加轻盈呼吸视差与主色调光尘微动效，告别低清正方形缩略图拉伸发糊。

### 4. 同启同退与自动启动
- **方案一（推荐 · 零后台常驻）**：控制舱内一键在桌面创建带原版图标的 **「Antigravity (美化版)」** 快捷方式（底层调用 `Launch-Antigravity.vbs`，自动兼容 `proxy-launcher.cmd` 代理脚本），启动时同步拉起美化，关闭 Antigravity 3 秒后美化进程自动退出。
- **方案二（开机静默待命）**：支持开机静默驻留系统托盘，Antigravity 未打开时自动降频至 `500ms` 深度休眠（0% GPU）。

---

## 环境要求

- Windows 10 / 11（x64）
- 系统自带 `.NET Framework 4.x`（使用 Windows 内置 `csc.exe` 编译，**无需安装 Visual Studio 或 .NET SDK**）
- Microsoft Edge WebView2 Runtime（Windows 10/11 通常已预装）
- （可选）Steam 版 Wallpaper Engine

---

## 快速开始

```powershell
# 1. 克隆仓库
git clone https://github.com/kailongshu/antigravity-desktop-beautify.git
cd antigravity-desktop-beautify

# 2. 一键下载 WebView2 依赖 + 拉取 wynneceles/ai-boot-animations 开屏素材 + 本地编译
powershell -ExecutionPolicy Bypass -File .\setup.ps1
# 如果不想下载官方开屏视频（仅使用自定义素材或内置矢量动画），可加参数：
# powershell -ExecutionPolicy Bypass -File .\setup.ps1 -SkipBootAssets

# 3. 启动体验
.\Start-AntigravityBeautify.bat
```

启动后点击 Antigravity 右侧边缘的 **512K 迷你试管胶囊** 即可展开控制舱，在 **「✨ 开启动画 & 外观」** 标签页点击 **「📌 创建桌面快捷方式」** 即可实现日常点击图标随 Antigravity 同启同退。

---

## 项目结构

```text
antigravity-desktop-beautify/
├── src/
│   ├── Program.cs                 # 单实例入口、系统托盘、窗口追踪与生命周期管理
│   ├── NativeWin32.cs             # Win32 / DWM 互操作（穿透、圆角、最大化对齐、DWM Thumbnail）
│   ├── AppConfig.cs               # JSON 配置持久化
│   ├── LocalMediaServer.cs        # 127.0.0.1 白名单 HTTP 206 Range 媒体流服务器
│   ├── WallpaperEngineService.cs  # Steam 账号识别、appworkshop_431960.acf 过滤与实时监听
│   ├── ScenePkgExtractor.cs       # 纯 C# scene.pkg / TEXB / LZ4 / DXT1-5 高清原纹理直解器
│   ├── LiveDwmWallpaperForm.cs    # Windows DWM 4K 60fps 桌面透视层（跟随桌面模式）
│   ├── OverlayForm.cs             # WebView2 开屏动画、倍速/点屏跳过与独立背景覆盖层
│   ├── PrismDockForm.cs           # 右侧 512K 迷你胶囊与统一展开控制舱宿主
│   └── PrismTelemetryService.cs   # 本地会话上下文估算与安全缓存清理
├── ui/
│   ├── overlay.html               # 开屏播放、4K 视频循环与 2K Scene 呼吸微粒子渲染
│   └── prism-dock.html            # 512K 液态试管、星空/液态银滑块、内置小红车壁纸库 UI
├── setup.ps1                      # 一键拉取依赖、开屏素材并编译
├── build.ps1                      # 使用 Windows 内置 csc.exe 本地编译
├── Launch-Antigravity.vbs         # 无黑框同启同退启动器（自动兼容 proxy-launcher.cmd）
└── Start-AntigravityBeautify.bat  # 快速重启/热替换启动脚本
```

## License

本项目原创源代码采用 [MIT License](LICENSE) 开源；由 `setup.ps1` 拉取的第三方开屏素材版权归原仓库作者所有，详见原仓库许可协议。
