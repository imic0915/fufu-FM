# Apple Music Desktop — 第一阶段：项目架构设计文档

> **当前阶段目标**：完成技术路线可行性评估、macOS Apple Music UI 在 WPF 中的还原方案、完整项目目录与模块划分、开发环境与 NuGet 依赖清单、C# 与 JavaScript 双向通信机制、Apple Music 用户授权与 Developer Token 安全方案、官方 API 限制梳理，以及后续开发路线图与风险清单。  
> **阶段边界**：本阶段仅输出并确认技术架构设计，暂不编写第二阶段 UI 与业务代码。

---

## 1. 整体技术方案可行性评估

### 1.1 综合结论

**整体方案可行，且“WPF 原生桌面外壳 + 隐藏式 WebView2 音频/授权内核 + Apple MusicKit JS v3 + Apple Music REST API + WinRT SMTC”是目前 Windows 平台上唯一完全合规、可落地且兼顾原生桌面体验的技术路线。**

项目核心能力可行性拆解如下：

| 核心能力 | 实现方式 | 可行性 | 说明 |
| :--- | :--- | :--- | :--- |
| Apple Music 官方账号登录与授权 | WebView2 承载 MusicKit JS v3 `music.authorize()` 弹窗 | **可行** | 由 Apple 官方登录页完成认证与 2FA，不伪造登录页 |
| 完整歌曲流媒体播放（含 DRM） | WebView2 Evergreen 内置 Widevine CDM + MusicKit JS v3 | **可行** | 支持 HLS + EME/Widevine DRM，最高 256 kbps AAC |
| 目录浏览、搜索、电台、个性化推荐 | Apple Music REST API (`v1/catalog/...`, `v1/me/recommendations` 等) | **可行** | 需有效的 Developer Token（目录）与 Music User Token（个性化） |
| 个人资料库读取与追加 | Apple Music API (`v1/me/library/...`) | **部分可行** | 支持读取资料库、添加到资料库、新建歌单及向歌单追加曲目；**不支持通过公开 API 删除资料库资源或删改歌单已有曲目** |
| 播放队列管理 | MusicKit JS v3 (`setQueue`, `playNext`, `playLater`, `clearQueue`, `changeToMediaAtIndex`) | **部分可行** | 原生无单条删除/拖拽方法，可通过“本地镜像 + `playNext(..., true)` 替换待播片段”合规实现 |
| 歌词显示 | WPF 原生歌词 UI + 仅合规数据源 | **受限可行** | **Apple 官方公开 REST API 与 MusicKit JS 不提供歌词正文或 TTML 时间戳**（仅提供 `hasLyrics` 布尔标记），需明确展示空状态或由用户导入合规本地歌词 |
| Windows 系统媒体控制 (SMTC) | WinRT `SystemMediaTransportControlsInterop.GetForWindow` + WebView2 禁用内置媒体键拦截 | **可行** | 支持媒体键、任务栏/锁屏媒体信息、封面缩略图与后台播放 |
| 独立 Windows x64 打包发布 | `dotnet publish -r win-x64` + Inno Setup / MSIX | **可行** | 支持随安装包检测或引导 WebView2 Evergreen Runtime |

### 1.2 前置现实环境核查（本机实测）

在开始设计前，已对当前工作环境进行了实测核查：

1. **操作系统**：Windows（注册表 Build `26300`，26H2，x64）。
2. **.NET SDK**：当前仅安装 **`.NET SDK 8.0.428`**（含 `Microsoft.WindowsDesktop.App 8.0.34`），**本机尚未安装 .NET 10 SDK**。
3. **WebView2 Runtime**：本机已安装 Evergreen WebView2 Runtime（版本 **`158.0.4370.45`**），可直接使用。
4. **Visual Studio**：未在默认路径检测到 `vswhere.exe`（后续第二阶段起可直接使用 `dotnet` CLI 编译运行，也可补充安装 Visual Studio 2022/2026 的 `.NET 桌面开发` 工作负载）。

> **架构决策（版本选择）**：结合任务要求“`.NET 10（如兼容性存在问题，可选择合适的稳定版本）`”与本机实测情况，本项目第一阶段确定以 **`.NET 8.0 LTS`（TFM：`net8.0-windows10.0.19041.0`）** 为基准稳定目标框架。原因：本机可直接编译运行无需额外升级环境；.NET 8 为长期支持版本，WPF、WebView2 与 C#/WinRT 互操作最为成熟；未来若需迁移至 .NET 10 LTS，仅需调整 `<TargetFramework>` 与对应扩展包主版本号即可平滑升级。

---

## 2. C# WPF + WebView2 + MusicKit JS 组合适配性分析

### 2.1 为什么必须采用“原生 WPF + 隐藏 WebView2 桥接”？

1. **Apple 未提供 Windows 原生 MusicKit SDK**：Swift 版 `MusicKit` 仅限 Apple 生态（macOS / iOS / iPadOS / tvOS / visionOS）。在 Windows 上，**MusicKit JS v3**（`https://js-cdn.music.apple.com/musickit/v3/musickit.js`）是 Apple 唯一官方支持的跨平台播放引擎与 OAuth 授权入口。
2. **DRM 解密能力要求**：Apple Music 完整曲目流采用加密 HLS + DRM 保护。在 Windows 桌面端，直接通过 `HttpClient` 下载音轨不仅无法播放加密流，而且抓取网页音频地址违反服务条款。WebView2 基于 Chromium 内核，自带完整的 **Encrypted Media Extensions (EME)** 与 **Widevine CDM**，可合规完成密钥协商与音频解码输出。
3. **彻底告别“网页套壳”**：在本架构中，主窗口中的 WebView2 **不渲染任何用户可见界面**（常驻隐藏或 `0x0` 宿主容器，仅充当无头音频引擎与认证宿主）；全部导航栏、专辑网格、歌曲列表、播放条、正在播放页、歌词视图、设置页均由 **WPF 原生 XAML 渲染**。唯一弹出可见 Web 内容仅发生在调用 `music.authorize()` 时弹出的 Apple 官方登录授权子窗口。

### 2.2 同类技术路线对比

| 技术栈 | UI 还原自由度 | 内存与启动开销 | Windows 系统集成 | 结论 |
| :--- | :--- | :--- | :--- | :--- |
| **WPF (.NET 8) + 隐藏 WebView2** | **极高**（可完全重写 `ControlTemplate` 还原 macOS 风格，不被系统控件束缚） | 中等（仅 1 个 WebView2 音频进程） | **极佳**（直接获取 `HWND`，无缝调用 `WindowChrome`、`WM_NCHITTEST` 与 `SMTC`） | **推荐采用** |
| WinUI 3 + WebView2 | 中等（默认强绑定 Fluent Design / Mica / 控件模板较封闭） | 中等 | 极佳 | 风格改造阻力大 |
| Electron + React/Vue | 高 | 较高（全套 UI 与播放都在 Chromium 进程内） | 需额外原生插件 (C++ Node Addon) 才能操作 SMTC | 不符合 C#/.NET 原生要求 |

### 2.3 WebView2 工程化关键注意点

1. **禁用 Chromium 抢占硬件媒体键**：Chromium 默认启用 `HardwareMediaKeyHandling`，会自行向 Windows 注册一条独立的 SMTC 会话，导致用户按键盘媒体键时同时触发 WebView2 内核与 WPF 主程序的逻辑（如一次按键跳两首歌）。因此创建 `CoreWebView2EnvironmentOptions` 时必须传入：
   `--disable-features=HardwareMediaKeyHandling`
2. **自定义本地虚拟域名映射**：MusicKit JS v3 的授权校验与 EME/DRM 要求运行在安全的 `https://` 上下文（不能用 `file:///`）。利用 `CoreWebView2.SetVirtualHostNameToFolderMapping` 将本地 `Web/` 目录映射为虚拟 HTTPS 域名（如 `https://app.applemusic.local/`），既不开启本地 HTTP 端口暴露风险，又满足 HTTPS 与同源策略。
3. **持久化 `UserDataFolder`**：必须将 WebView2 的 `UserDataFolder` 显式指向 `%LocalAppData%\AppleMusicDesktop\WebView2Data`，避免安装到受保护目录（如 `Program Files`）后无写入权限，并确保 Apple 登录状态、Cookies 与 Widevine 证书持久保存。

---

## 3. macOS Apple Music UI 在 WPF 中的还原方式

本项目禁止使用传统 WPF 默认控件样式，也不以 Windows Fluent Design（大面积 Mica/亚克力毛玻璃）作为主设计语言，而是从设计规范层系统性移植 **macOS 原生 Apple Music** 的视觉与交互体系。

### 3.1 窗口与顶部工具栏 (`WindowChrome` + `HwndSource`)

- **自定义非客户区**：使用 WPF `System.Windows.Shell.WindowChrome`（`CaptionHeight="52"`、`GlassFrameThickness="0"`、`CornerRadius` 由 Windows 11 系统自动提供或适配圆角）消除传统 Windows 标题栏，构建与 macOS Apple Music 高度一致的 **52px 一体化顶部工具栏**。
- **保留 Windows 原生能力**：
  - 通过 `HwndSource.AddHook` 拦截 Win32 消息 `WM_NCHITTEST`，在鼠标悬停于自定义“最大化/还原”按钮区域时返回 `HTMAXBUTTON`（`9`），从而完整支持 **Windows 11 Snap Layouts（贴靠布局）**、双击标题栏最大化与边缘拖拽调整大小。
  - 工具栏右侧保留极简线条风格的“最小化 / 最大化 / 关闭”窗口控制按钮，悬停微弱高亮，关闭按钮悬停仅轻度着色，避免传统厚重 Win32 按钮破坏观感。
- **顶部工具栏内容分区**：
  - **左侧**：侧边栏折叠切换按钮 + 后退/前进历史导航按钮组（`<` / `>`，禁用态降透明度）。
  - **中央**：当前页面标题或紧凑搜索胶囊入口（在非 Search 页提供快捷跳转或即时过滤）。
  - **右侧**：Apple Music 账号头像/授权状态徽章 + 设置入口。

### 3.2 色彩系统与背景层次（默认深色，支持浅色切换）

通过 `Resources/Themes/Dark.xaml` 与 `Resources/Themes/Light.xaml` 两套动态 `ResourceDictionary` 统一管控语义化颜色 Token（禁止硬编码颜色）：

| 语义 Token | 深色模式参考色值 (macOS Dark) | 浅色模式参考色值 (macOS Light) | 用途 |
| :--- | :--- | :--- | :--- |
| `BgSidebarBrush` | `#232325` | `#F5F5F7` | 左侧导航栏纯色微层次底色（无重度毛玻璃） |
| `BgContentBrush` | `#1C1C1E` | `#FFFFFF` | 中央主内容区画布底色 |
| `BgElevatedBrush` | `#2C2C2E` | `#F2F2F7` | 卡片、下拉菜单、右键菜单、弹出层底色 |
| `BgPlayerBarBrush` | `#252527` | `#FAFAFC` | 底部固定播放栏底色 |
| `BorderHairlineBrush` | `#38383A` | `#E5E5EA` | 1px 极细分割线（macOS 标志性边界） |
| `AccentRedBrush` | `#FA243C` | `#FA233B` | Apple Music 标志红（激活导航项、播放按钮、进度高亮） |
| `TextPrimaryBrush` | `#FFFFFF` (92%) | `#1D1D1F` | 主标题、当前歌词、选中歌曲名 |
| `TextSecondaryBrush` | `#EBEBF5` (60%) | `#6E6E73` | 艺术家名、专辑副标题、未高亮歌词 |
| `TextTertiaryBrush` | `#EBEBF5` (30%) | `#AEAEB2` | 曲目时长、索引编号、占位提示 |
| `HoverOverlayBrush` | `#14FFFFFF` | `#0C000000` | 列表行、导航项、按钮轻量悬停态 |

### 3.3 字体层级与图标体系

- **字体回退链**：定义 `AppFontFamily` 资源为 `"SF Pro Display, SF Pro Text, Segoe UI Variable, Segoe UI, Microsoft YaHei UI"`。若用户本机安装了 SF Pro 字体则自动生效；未安装时由 `Segoe UI Variable`（Windows 11 原生现代无衬线字体）与 `Microsoft YaHei UI`（中文优雅兜底）无缝衔接。字号与字重遵循 Apple HIG 层级（PageTitle `28px Bold`、SectionHeader `20px Bold`、CardTitle `13px SemiBold`、Body `13px Regular`、Caption `11px Medium`）。
- **SF Symbols 风格线性图标**：不引入粗糙位图或 Windows MDL2 图标，全部采用自绘轻量 **`StreamGeometry` 矢量路径字典**（统一 `StrokeThickness="1.5"`、`StrokeLineJoin="Round"`、`StrokeStartLineCap="Round"`），可随主题色和强调色即时切换填充与描边。

### 3.4 空间布局、控件还原与微交互动画

- **整体四区结构**：顶部工具栏（`52px`）+ 中部三栏（左侧可折叠侧边栏 `220px` + 中央滚动视图 `*` + 可选右侧滑出式“待播队列 / 歌词”侧面板 `320px`）+ 底部固定播放栏（`72px`）。
- **响应式断点**：
  - **宽屏 (`>= 1100px`)**：完整显示 `220px` 侧边栏（含 `Apple Music` 分组与 `资料库` 分组）+ 5~6 列专辑网格。
  - **中屏 (`800px ~ 1099px`)**：侧边栏收窄至 `185px`（或保留图标加紧凑文字），网格自动流式降为 3~4 列。
  - **窄屏 (`< 800px`)**：侧边栏自动折叠为 `56px` 图标导轨（支持按钮展开覆盖层）。
  - **全屏沉浸播放 (`NowPlayingView`)**：点击底部播放栏封面或展开按钮，平滑切入以大尺寸圆角封面（含柔和高斯取色氛围底色）、居中控制区与右侧逐行歌词分栏展示的沉浸播放界面。
- **macOS 标志性控件与微交互**：
  - **AlbumCard / PlaylistCard**：`8px` 圆角封面 + `1px` 内描边防白底融合；悬停时封面右上/左下渐显磨砂半透明圆形播放按钮与“更多 `...`”菜单按钮，并伴随 `150ms` 轻微透明度/缩放反馈。
  - **SongRow**：固定行高 `48px`（含封面缩略图）或专辑内紧凑行高 `38px`；悬停时曲目序号自动切换为“播放三角”按钮，右侧显露喜爱（红心）与 `...` 菜单；支持双击整行立即播放与右键弹出定制样式的 `ContextMenu`。
  - **滚动条 (`ScrollViewer`)**：重写模板，平时隐藏或仅保留 `6px` 极细半透明圆角滑块，鼠标进入滚动区域时柔和显现。
  - **页面转场动画**：导航切换使用 `180ms` `CubicEase(EaseOut)` 微幅淡入与纵向 `8px` 位移过渡；侧边栏折叠与右侧队列抽屉采用流畅展开动画。

---

## 4. 完整项目目录结构与模块职责

```text
AppleMusicDesktop.sln
├── docs/
│   └── 01-architecture-design.md          # 第一阶段架构设计文档
├── src/
│   └── AppleMusicDesktop/
│       ├── AppleMusicDesktop.csproj       # net8.0-windows10.0.19041.0, UseWPF=true
│       ├── App.xaml / App.xaml.cs         # DI 容器装配、全局异常处理、主题初始化
│       ├── MainWindow.xaml / .cs          # 主壳窗口、WindowChrome、WM_NCHITTEST 与 HWND 绑定
│       │
│       ├── Configuration/
│       │   ├── AppOptions.cs              # 应用配置模型（主题、音质偏好、存储路径）
│       │   └── TokenConfigStore.cs        # Developer Token / User Token DPAPI 加密持久化
│       │
│       ├── Models/
│       │   ├── Song.cs                    # 歌曲领域模型（含 hasLyrics、explicit、artworkUrl）
│       │   ├── Album.cs                   # 专辑模型（含发行日、曲目数、版权/编者注）
│       │   ├── Artist.cs                  # 艺人模型（含热门曲目、专辑、单曲/EP、相关艺人）
│       │   ├── Playlist.cs                # 歌单模型（区分 Catalog 与 Library 类型）
│       │   ├── RadioStation.cs            # 电台模型（Apple Music 1 / Hits / Country / 个人电台）
│       │   ├── PlaybackState.cs           # 播放状态枚举与实时进度/音量/循环/随机快照
│       │   ├── QueueItem.cs               # 队列项模型（区分正在播放与待播区）
│       │   ├── LyricLine.cs               # 歌词模型（同步时间戳行 / 纯文本行 / 音源类型）
│       │   └── NavigationItem.cs          # 侧边栏导航与历史栈条目
│       │
│       ├── Services/
│       │   ├── Interfaces/                # 服务抽象接口（便于解耦与单元测试）
│       │   │   ├── IAppleMusicApiService.cs
│       │   │   ├── IMusicKitBridgeService.cs
│       │   │   ├── IAuthenticationService.cs
│       │   │   ├── IPlaybackService.cs
│       │   │   ├── IQueueService.cs
│       │   │   ├── ILibraryService.cs
│       │   │   ├── ISearchService.cs
│       │   │   ├── ILyricsService.cs
│       │   │   ├── INavigationService.cs
│       │   │   └── ISettingsService.cs
│       │   ├── AppleMusicApiService.cs    # HttpClient 封装、Storefront、429 退避重试、REST 解析
│       │   ├── MusicKitBridgeService.cs   # WebView2 生命周期、虚拟域名、双向 JSON RPC 核心
│       │   ├── AuthenticationService.cs   # 登录状态机、Authorize 弹窗协调、Token 校验与登出
│       │   ├── PlaybackService.cs         # 播放控制、本地 60fps 进度插值、错误恢复
│       │   ├── QueueService.cs            # 本地队列镜像、playNext/playLater、无中断待播重排
│       │   ├── LibraryService.cs          # 资料库分页拉取、添加资料库、创建歌单、添加曲目、评分
│       │   ├── SearchService.cs           # 防抖搜索与搜索建议
│       │   ├── LyricsService.cs           # 官方 hasLyrics 判定、合规状态展示、可选本地 LRC 解析
│       │   ├── NavigationService.cs       # 视图路由与 Back/Forward 历史堆栈管理
│       │   └── SettingsService.cs         # JSON 设置读写与主题动态切换
│       │
│       ├── WindowsIntegration/
│       │   ├── SmtcService.cs             # SystemMediaTransportControlsInterop.GetForWindow 集成
│       │   ├── ArtworkCacheService.cs     # 专辑封面缩略图内存/磁盘缓存（供 SMTC DisplayUpdater 使用）
│       │   └── WindowChromeHelper.cs      # Win32 WM_NCHITTEST (HTMAXBUTTON) 贴靠布局支持
│       │
│       ├── ViewModels/
│       │   ├── ViewModelBase.cs           # 继承 ObservableObject，提供 IsBusy/ErrorMessage 公共状态
│       │   ├── MainViewModel.cs           # 窗口骨架、侧边栏折叠、历史导航、面板显隐、弹窗状态
│       │   ├── HomeViewModel.cs           # Listen Now（最近播放、为你推荐、重度常听）
│       │   ├── BrowseViewModel.cs         # Browse（排行榜、新发行、流派分类）
│       │   ├── RadioViewModel.cs          # Radio（Apple Music 直播电台、最近电台）
│       │   ├── SearchViewModel.cs         # Search（防抖检索、分类过滤、热门搜索）
│       │   ├── LibraryViewModel.cs        # Library（最近添加、艺人、专辑、歌曲、歌单）
│       │   ├── AlbumViewModel.cs          # 专辑详情页
│       │   ├── ArtistViewModel.cs         # 艺人详情页
│       │   ├── PlaylistViewModel.cs       # 歌单详情页
│       │   ├── PlayerViewModel.cs         # 底部播放栏、NowPlaying 全屏页与右侧 Queue 抽屉状态
│       │   ├── LyricsViewModel.cs         # 歌词行高亮、字体大小调节、自动滚动状态
│       │   └── SettingsViewModel.cs       # 账号状态、Developer Token 配置、主题与音质偏好
│       │
│       ├── Views/
│       │   ├── HomeView.xaml / .cs
│       │   ├── BrowseView.xaml / .cs
│       │   ├── RadioView.xaml / .cs
│       │   ├── SearchView.xaml / .cs
│       │   ├── LibraryView.xaml / .cs
│       │   ├── AlbumView.xaml / .cs
│       │   ├── ArtistView.xaml / .cs
│       │   ├── PlaylistView.xaml / .cs
│       │   ├── NowPlayingView.xaml / .cs  # 沉浸式全屏正在播放视图
│       │   ├── LyricsView.xaml / .cs      # 独立/分栏歌词视图
│       │   ├── SettingsView.xaml / .cs
│       │   └── AuthDialogWindow.xaml /.cs # 承载 Apple 官方授权页的子 WebView2 弹窗
│       │
│       ├── Controls/                      # 纯 UI 可复用自定义用户控件
│       │   ├── TitleBarControl.xaml / .cs
│       │   ├── SidebarControl.xaml / .cs
│       │   ├── PlayerBarControl.xaml / .cs
│       │   ├── QueueDrawerControl.xaml / .cs
│       │   ├── AlbumCard.xaml / .cs
│       │   ├── PlaylistCard.xaml / .cs
│       │   ├── SongRow.xaml / .cs
│       │   ├── InteractiveProgressBar.xaml / .cs
│       │   └── LyricsControl.xaml / .cs
│       │
│       ├── Converters/                    # 值转换器（时间格式化、封面 URL 尺寸替换、布尔反转等）
│       ├── Helpers/                       # 扩展方法、VisualTree 辅助、AsyncLock 等
│       ├── Resources/
│       │   ├── Themes/
│       │   │   ├── Dark.xaml
│       │   │   └── Light.xaml
│       │   ├── Styles/
│       │   │   ├── Typography.xaml
│       │   │   ├── Buttons.xaml
│       │   │   ├── ScrollBars.xaml
│       │   │   ├── ListControls.xaml
│       │   │   └── ContextMenus.xaml
│       │   ├── Icons/
│       │   │   └── SfStyleIcons.xaml      # StreamGeometry 线性图标字典
│       │   └── Templates/
│       │       └── ViewDataTemplates.xaml # ViewModel -> View 自动映射模板
│       ├── Assets/
│       │   ├── Images/                    # 默认空封面占位图、应用图标 (.ico)
│       │   └── Fonts/                     # 预留合规开源/授权字体或仅使用系统字体回退
│       └── Web/                           # 随输出目录拷贝，映射至 https://app.applemusic.local/
│           ├── index.html                 # 极简宿主页（加载官方 MusicKit v3 CDN 脚本）
│           └── musickit-bridge.js         # MusicKit v3 事件监听与双向消息处理器
│
├── tools/
│   └── TokenGenerator/                    # 独立本地 CLI 工具（不打包进桌面客户端！）
│       ├── TokenGenerator.csproj          # 用于开发者在本地用 .p8 私钥签发 Developer Token
│       └── Program.cs
│
└── tests/
    └── AppleMusicDesktop.Tests/           # xUnit 单元测试项目
        ├── AppleMusicDesktop.Tests.csproj
        ├── BridgeProtocolTests.cs
        ├── QueueServiceTests.cs
        └── ArtworkUrlFormatterTests.cs
```

### 核心层职责划分原则

- **View 层**：仅负责 XAML 布局、视觉状态与事件转命令（`MainWindow.xaml.cs` 仅保留 `WindowChrome` Hook、WebView2 宿主容器挂载与 SMTC `HWND` 注入，绝不编写业务逻辑）。
- **ViewModel 层**：基于 `CommunityToolkit.Mvvm`，持有界面展示状态与命令，调用 Service 层接口并通过 `Dispatcher` 安全更新 UI。
- **Service 层**：封装 Apple Music REST API、WebView2 通信桥、播放队列镜像与持久化；不直接引用任何 WPF `FrameworkElement` 控件。
- **WebView2 & JS Bridge 层**：`Web/` 仅保留最小化的 MusicKit JS v3 运行时封装，不承担路由、列表渲染或界面状态。
- **WindowsIntegration 层**：集中隔离所有 WinRT / Win32 P/Invoke 代码，保证主业务可测试且不与操作系统 API 强耦合。

---

## 5. 开发环境与 NuGet 包清单

### 5.1 开发与运行环境要求

| 项目 | 推荐规格 | 本机当前实测状态 |
| :--- | :--- | :--- |
| 操作系统 | Windows 10 (19041+) / Windows 11 x64 | Windows Build `26300` (26H2) — **满足** |
| .NET SDK | **.NET 8.0 SDK**（稳定 LTS；后续可平滑升至 .NET 10） | 已安装 **`.NET 8.0.428`** — **满足** |
| 目标框架 (TFM) | `net8.0-windows10.0.19041.0` | 原生自动包含 WinRT `Windows.Media` API，无需安装旧版 SDK Contracts |
| IDE | Visual Studio 2022 (17.8+) `.NET 桌面开发` 工作负载，或 VS Code + C# Dev Kit | 本机暂未检测到 VS（可用 `dotnet` CLI 或补装 VS Community） |
| 浏览器内核 | Microsoft Edge WebView2 Evergreen Runtime | 本机已安装 **`158.0.4370.45`** — **满足** |
| Apple 账号前置 | 有效 Apple Developer Program 账号（生成 MusicKit `.p8` 密钥）+ Apple Music 订阅账号（用于完整播放测试） | 待开发者在后续第三阶段准备 |

### 5.2 主程序 (`AppleMusicDesktop.csproj`) NuGet 依赖清单

严格控制第三方依赖数量，仅引入经过官方/微软验证且与 `.NET 8.0` 完全兼容的核心包：

| NuGet 包名 | 推荐版本 | 用途说明 | 备注 |
| :--- | :--- | :--- | :--- |
| `CommunityToolkit.Mvvm` | `8.4.2` | `[ObservableProperty]`、`[RelayCommand]`、强类型消息机制 | 微软官方 MVVM 工具包 |
| `Microsoft.Web.WebView2` | `1.0.4370.26` | WPF `WebView2` 控件与 `CoreWebView2` 运行时 API | 与本机 158.x 运行时兼容 |
| `Microsoft.Extensions.DependencyInjection` | `8.0.1` | 轻量级依赖注入容器，对齐 .NET 8 版本线 | 无版本滚前警告 |
| `Microsoft.Extensions.Http` | `8.0.1` | `IHttpClientFactory` 管理 Apple Music REST API 连接池与重试管道 | 对齐 .NET 8 版本线 |
| `System.Security.Cryptography.ProtectedData` | `8.0.0` | Windows DPAPI 加密，保护本地保存的 Token 凭证 | 仅限 Windows 平台 |

> **说明**：
> 1. **JSON 序列化**：直接使用 .NET 8 内置的 `System.Text.Json`，无需引入 `Newtonsoft.Json`。
> 2. **SMTC 互操作**：通过在 `.csproj` 设置 `<TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>`，C#/WinRT 会自动注入 `Windows.Media.SystemMediaTransportControls` 与 `SystemMediaTransportControlsInterop.GetForWindow(hwnd)`，**不再需要**旧版 .NET Framework 时代的 `Microsoft.Windows.SDK.Contracts` 或已被移除的 `WindowsRuntimeMarshal`。
> 3. **UI 皮肤包**：**不引入** `WPF-UI`、`MahApps.Metro`、`MaterialDesignInXamlToolkit` 等第三方主题库，以免其内置 Fluent/Material 样式与 macOS Apple Music 视觉规范冲突。

### 5.3 开发者工具 (`tools/TokenGenerator.csproj`) 独立依赖

| NuGet 包名 | 推荐版本 | 用途说明 |
| :--- | :--- | :--- |
| `Microsoft.IdentityModel.JsonWebTokens` | `8.2.1` | 仅在独立开发工具中结合 `.p8` ECDSA 私钥签发 `ES256` Developer Token（**绝不引用到桌面主程序中**） |

---

## 6. C# 与 JavaScript 双向通信机制设计

放弃拼接字符串调用 `ExecuteScriptAsync("func('" + arg + "')")` 的脆弱方式（易受转义、注入和返回值反序列化问题影响），统一采用 **WebView2 原生消息通道（`PostWebMessageAsJson` + `WebMessageReceived`）封装为“异步请求/响应 RPC + 单向事件推送”双通道协议**。

### 6.1 通信架构与安全约束

1. **虚拟宿主域名**：WebView2 初始化后调用：
   `coreWebView2.SetVirtualHostNameToFolderMapping("app.applemusic.local", webFolderPath, CoreWebView2HostResourceAccessKind.Allow)`
   并导航至 `https://app.applemusic.local/index.html`。
2. **源校验（Origin Guard）**：C# 端 `WebMessageReceived` 处理器必须校验 `e.Source` 必须以 `https://app.applemusic.local/` 开头，拒绝来自任何第三方页面或弹窗的消息。
3. **WebView2 权限收敛**：生产模式下关闭 `AreDefaultContextMenusEnabled`、`IsStatusBarEnabled`、`AreDevToolsEnabled`（仅 `DEBUG` 编译开启 DevTools 调试）。

### 6.2 消息信封协议（JSON Schema 约定）

#### (1) C# -> JS：命令请求 (`BridgeCommand`)

```json
{
  "id": "cmd_8f3a91c2",
  "type": "command",
  "action": "playback.setQueue",
  "payload": {
    "kind": "album",
    "id": "1445284008",
    "startWith": 0,
    "startPlaying": true
  }
}
```

#### (2) JS -> C#：命令响应 (`BridgeResponse`)

```json
{
  "id": "cmd_8f3a91c2",
  "type": "response",
  "ok": true,
  "data": {
    "queueCount": 12
  },
  "error": null
}
```

C# 端使用 `ConcurrentDictionary<string, TaskCompletionSource<JsonElement?>>` 关联 `id` 与异步等待任务，设置默认超时（普通命令 10 秒，`auth.authorize` 交互式登录弹窗 180 秒）。

#### (3) JS -> C#：事件推送 (`BridgeEvent`)

```json
{
  "type": "event",
  "eventName": "playback.stateChanged",
  "payload": {
    "state": "playing",
    "isPlaying": true,
    "currentTime": 42.31,
    "duration": 215.40
  }
}
```

### 6.3 核心桥接接口清单

| 分类 | C# -> JS `action` | JS 侧对应 MusicKit JS v3 调用 |
| :--- | :--- | :--- |
| **初始化** | `musickit.configure` | `await MusicKit.configure({ developerToken, app })` |
| **授权** | `auth.authorize` / `auth.unauthorize` / `auth.status` | `await music.authorize()` / `await music.unauthorize()` / 读取 `isAuthorized`、`musicUserToken`、`storefrontId` |
| **队列** | `queue.set` / `queue.playNext` / `queue.playLater` / `queue.replaceUpcoming` / `queue.clear` / `queue.changeIndex` | `setQueue(...)` / `playNext(...)` / `playLater(...)` / `playNext({ items }, true)` / `clearQueue()` / `changeToMediaAtIndex(idx)` |
| **播控** | `playback.play` / `playback.pause` / `playback.stop` / `playback.next` / `playback.previous` / `playback.seek` / `playback.setVolume` / `playback.setRepeat` / `playback.setShuffle` / `playback.setBitrate` | `play()` / `pause()` / `stop()` / `skipToNextItem()` / `skipToPreviousItem()` / `seekToTime(sec)` / `volume` / `repeatMode` / `shuffleMode` / `bitrate` |
| **直通 API** | `api.passthrough`（可选辅助，默认 REST 请求由 C# `HttpClient` 发起） | `await music.api.music(path, queryParams)` |

JS 侧订阅官方事件并标准化上报 C#：
- `musickitloaded` -> 上报 `bridge.sdkReady`
- `authorizationStatusDidChange` -> 上报 `auth.statusChanged`
- `playbackStateDidChange` -> 上报 `playback.stateChanged`
- `nowPlayingItemDidChange` -> 上报 `playback.nowPlayingChanged`
- `playbackTimeDidChange` -> **节流至每 500ms 同步一次校准锚点**（C# `PlaybackService` 在本地使用 `DispatcherTimer` 做 60fps 线性插值推进进度条，避免高频跨进程 JSON 消息引起卡顿）
- `queueItemsDidChange` / `queuePositionDidChange` -> 上报 `queue.changed`
- `mediaPlaybackError` -> 上报 `playback.error`

### 6.4 启动与播放交互时序

```mermaid
sequenceDiagram
    participant App as "WPF 主程序 (C#)"
    participant WV2 as "隐藏 WebView2 (https://app.applemusic.local)"
    participant MK as "MusicKit JS v3"
    participant Apple as "Apple Auth / Streaming"

    App->>WV2: 创建同一 CoreWebView2Environment 并映射 Web/ 目录
    WV2->>MK: 加载 musickit.js，触发 musickitloaded
    WV2-->>App: PostMessage: event = bridge.sdkReady
    App->>WV2: Command: musickit.configure(developerToken)
    WV2->>MK: await MusicKit.configure(...)
    MK-->>WV2: 实例就绪（自动恢复已持久化 UserDataFolder 登录态）
    WV2-->>App: Response: ok = true, isAuthorized, storefrontId

    Note over App,Apple: 播放触发流程
    App->>WV2: Command: queue.set + playback.play
    WV2->>MK: await music.setQueue(...) & await music.play()
    MK->>Apple: 请求 Widevine DRM License 与加密 HLS 音频流
    MK-->>WV2: playbackStateDidChange / nowPlayingItemDidChange
    WV2-->>App: Event: playback.nowPlayingChanged + stateChanged
    App->>App: 更新 PlayerViewModel 与 Windows SMTC DisplayUpdater
```

---

## 7. Apple Music 用户授权机制设计

严格遵循 Apple 官方授权规范：**禁止内置模拟 Apple ID 表单，禁止截取或记录用户账号密码**。

### 7.1 授权交互流程（`NewWindowRequested` + 同环境子窗口）

1. 用户在 WPF 设置页或顶部登录按钮点击 **“使用 Apple 账号登录”**。
2. C# `AuthenticationService` 检查本地是否已配置有效的 Developer Token（若未配置，则引导至设置页配置，不使用虚假凭证）。
3. C# 向隐藏主 WebView2 发送 `auth.authorize` 命令，JS 调用 `await music.authorize()`。
4. MusicKit JS 内部通过 `window.open('https://authorize.music.apple.com/...')` 拉起 Apple 官方授权窗口。
5. **关键技术点**：C# 在主 WebView2 上监听 `CoreWebView2.NewWindowRequested`：
   - 调用 `var deferral = e.GetDeferral();` 挂起事件。
   - 检查请求 URI 属于 Apple 授权相关域名（如 `authorize.music.apple.com` / `appleid.apple.com`）。
   - 创建原生无干扰弹窗 `AuthDialogWindow`（WPF 窗口），其内部子 `WebView2` 使用**与主 WebView2 完全相同的 `CoreWebView2Environment`（同一个 `UserDataFolder` 和参数）**进行 `EnsureCoreWebView2Async(sharedEnv)`。
   - 将 `e.NewWindow = authDialogWebView.CoreWebView2;` 后完成 `deferral.Complete()`。
   - **为什么必须这样做**：如果把 `e.NewWindow` 指向主 WebView2 自身，会覆盖宿主页面并破坏 `window.opener` 通信；只有交给同环境的独立子 WebView2 窗口，Apple 授权页完成登录/2FA/点击“允许”后，才能通过 `window.opener.postMessage` 将 **Music User Token (MUT)** 安全回传给主页面里的 MusicKit JS 实例，并自动触发子窗口的 `WindowCloseRequested` 关闭弹窗。

### 7.2 Token 存储、同步与安全边界

- **双重持久化**：
  - MusicKit JS 内部会在共享的 `UserDataFolder`（IndexedDB / LocalStorage / Cookie）中保存会话。
  - JS 获取到 `music.musicUserToken` 与 `music.storefrontId` 后，通过桥接回传给 C# `AuthenticationService`；C# 直接注入给 `AppleMusicApiService` 的内存请求头（`Music-User-Token`），并使用 **Windows DPAPI (`ProtectedData.Protect`, `DataProtectionScope.CurrentUser`)** 加密保存至 `%LocalAppData%\AppleMusicDesktop\session.dat`。
- **日志脱敏**：任何日志系统、异常堆栈、控制台输出**严禁打印** `DeveloperToken` 与 `MusicUserToken` 完整字符串。
- **过期与失效处理**：
  - Apple 签发的 `Music User Token` 有效期通常为 **6 个月**（由 Apple 服务端管控，开发者无法手动延期）。
  - 当 `AppleMusicApiService` 收到 `HTTP 401 Unauthorized` 或 `403 Forbidden`，或 MusicKit JS 触发 `authorizationStatusDidChange` 变为未授权时，自动清除失效的本地用户令牌、将状态设为“授权已过期”，并在 UI 弹出友好提示引导用户重新授权。
- **退出登录**：用户点击“退出登录”时，依次执行 `await music.unauthorize()`、清除内存 Token、删除 DPAPI 本地凭据文件并清空用户资料库缓存。

---

## 8. Developer Token 安全生成与管理方案

### 8.1 Apple 官方签名规范

Apple Music API 要求所有请求在 HTTP 头携带 `Authorization: Bearer <DeveloperToken>`，该 Token 为标准 **JWT**：

- **Header**：
  - `alg`：必须为 **`ES256`**（基于 P-256 曲线的 ECDSA + SHA-256 签名，其他算法会直接返回 `401`）。
  - `kid`：Apple Developer 后台生成的 10 位 MusicKit Key ID。
- **Claims Payload**：
  - `iss`：10 位 Apple Developer Team ID。
  - `iat`：签发时间戳（UTC 秒）。
  - `exp`：过期时间戳（UTC 秒，**最长不得超过签发时间起 6 个月 / `15,777,000` 秒**）。
  - `origin`（Web / MusicKit JS 强烈推荐）：允许使用该 Token 的源域名数组，例如 `["https://app.applemusic.local"]`，防止 Token 被第三方网页盗用。

### 8.2 安全管理架构（绝不硬编码 `.p8` 私钥）

**硬性安全底线**：Apple 下载的 `.p8` 私钥文件相当于开发者身份最高凭证，**绝对禁止编译进 WPF 客户端程序集、嵌入资源文件或提交到任何 Git 仓库**。

本项目采用 **“双模式 Token 供给架构”**，同时满足个人开发调试与公开分发两种场景：

#### 模式 A：个人开发 / 自建运行模式（零服务器成本）

1. 在仓库独立工具目录 `tools/TokenGenerator/` 中提供离线 CLI 签名工具（不参与主程序打包）。
2. 开发者使用自己的 Apple Developer 账号生成 MusicKit `.p8` 私钥后，在本地运行 `TokenGenerator` 传入 `.p8`、`KeyId`、`TeamId` 与 `origin`（`https://app.applemusic.local`），在本地生成有效期可控的 JWT 字符串。
3. 在 WPF 客户端 **“设置 -> 开发者令牌配置”** 入口中粘贴导入该 Developer Token JWT（或通过本地受保护配置文件/Token Server URL 拉取）。
4. 客户端通过 `System.IdentityModel` / JWT Payload Base64 解码验证其格式与 `exp` 未过期后，利用 **DPAPI** 加密保存至本地。

#### 模式 B：公开发布 / 多用户分发模式（Token Broker 后端服务）

若未来面向普通用户公开发行（终端用户没有 Apple Developer 账号），必须部署一个极轻量的 **HTTPS Token Broker 服务**：

- **职责**：仅服务端持有 `.p8` 私钥（存放在环境变量 / Key Vault），对外提供唯一接口 `GET https://your-token-api.example.com/v1/musickit/token`，动态签发**短有效期（如 1~7 天）且绑定 `origin` 的 Developer Token**。
- **客户端配合**：在 `SettingsView` 支持配置“Token 服务器地址”与“手动 Developer Token”两种来源，并内置过期前自动续期刷新逻辑。
- **部署成本估算**：
  - 使用 Cloudflare Workers / Azure Functions (Consumption) / Vercel Serverless 部署单文件签名接口，个人及中小型分发量下**月均成本约 \$0 ~ \$5**（免费额度内通常为 \$0）；域名与 HTTPS 证书约 \$10/年（Cloudflare Pages/Workers 自带免费 `workers.dev` TLS 域名可用于测试）。
  - 需配套基础限流（Rate Limit）与客户端版本头校验，防止令牌接口被恶意刷取配额。

---

## 9. 官方 API 无法实现或存在限制的功能清单（含合规替代方案）

在正式写业务代码前，必须明确划清官方能力边界，不虚构接口、不逆向破解私有协议：

| 序号 | 功能点 | 官方限制与原因（经文档核实） | 本项目合规处理与替代方案 |
| :--- | :--- | :--- | :--- |
| 1 | **获取官方歌词正文与逐字/逐行时间戳** | Apple Music 公开 REST API 仅在歌曲属性中提供布尔值 `hasLyrics`，**没有任何公开接口可返回歌词文本或内部 TTML 同步文件**；抓取内部加密私有接口违反 Apple 服务条款。 | 1. 完整实现苹果风格的歌词界面（同步滚动状态、纯文本状态、字体大小调节、全屏切换）。<br>2. 优先检测 `hasLyrics`，在无合法歌词源时**清晰展示“受 Apple 官方 API 限制，暂无法直接获取官方歌词”合规空状态**，绝不伪造时间轴或抓取私有接口。<br>3. 后续可选在设置中提供**用户手动导入本地 `.lrc` 歌词文件**或由用户自行对接合法授权的第三方歌词服务。 |
| 2 | **从个人资料库删除歌曲/专辑，或从云端歌单移除/调整已有曲目** | Apple Music API 仅开放 `POST /v1/me/library`（加入资料库）、`POST /v1/me/library/playlists`（新建歌单）、`POST /v1/me/library/playlists/{id}/tracks`（追加曲目），**不提供公开的 `DELETE /v1/me/library/...` 资源删除接口**（`DELETE` 仅支持评分 `/v1/me/ratings/...`）。 | 1. 全面支持添加至资料库、新建歌单、向歌单添加歌曲、以及设置/取消“喜爱/减少推荐”评分 (`PUT`/`DELETE` `/v1/me/ratings/...`)。<br>2. 对于“从资料库永久移除/删减歌单旧曲目”操作，在 UI 与右键菜单中给出明确提示，引导至 Apple 官方客户端完成云端删除。 |
| 3 | **播放队列的单条删除与任意拖拽重排** | MusicKit JS v3 未暴露原生的 `queue.remove(index)` 或 `moveItem(from, to)` 公开方法，仅支持 `setQueue`、`clearQueue`、`playNext(options, clear)`、`playLater`、`changeToMediaAtIndex`。 | 1. 由 C# `QueueService` 维护本地队列状态镜像。<br>2. 当用户在“待播队列”删除或重排**当前播放曲目之后的歌曲**时，计算新的待播序列，通过桥接调用 `music.playNext({ items: upcomingList }, true)`（利用第二个参数 `clear=true` 清空并替换后续队列），做到**不中断当前正在播放的歌曲**即可完成删改排序。 |
| 4 | **无损音频 (ALAC) 与空间音频 (Dolby Atmos)** | MusicKit JS v3 在 Windows/Chromium 环境下仅支持通过 EME/Widevine 播放 AAC 音频流（`MusicKit.PlaybackBitrate.HIGH` 为 256 kbps、`STANDARD` 为 64 kbps），不支持无损与全景声解码。 | 在设置页准确标注音质选项为“高音质 (256 kbps AAC)”与“标准 (64 kbps AAC)”，不虚标“无损开关”。 |
| 5 | **离线缓存与音频文件下载** | 受 FairPlay / Widevine DRM 策略约束，MusicKit JS 禁止拦截、导出或缓存加密音频流进行离线播放。 | 仅支持在线流媒体播放；网络异常时给出断点提示与自动重试机制，不提供离线下载模块。 |
| 6 | **非订阅用户完整播放** | 未登录 Apple ID 或未开通有效 Apple Music 会员的账号，MusicKit JS 仅允许试听官方提供的 30 秒试听片段（部分曲目无预览）。 | 登录状态栏明确区分“未登录 / 已登录（无订阅仅试听）/ 已订阅（完整播放）”，并在触发试听限制时引导授权与确认订阅。 |
| 7 | **动态专辑封面 (Animated Artwork)** | 并非所有专辑均具备动态封面；仅部分专辑可通过扩展查询 `extend=editorialVideo` 获取封面动态 HLS 资产。 | 默认渲染高分辨率静态封面（`{w}x{h}bb.jpg`）；在 `NowPlayingView` 预留渐进增强支持，仅当返回合法 `editorialVideo` 字段时按需展示静态降级或合规渲染，不硬性假定全部专辑均支持。 |

---

## 10. 后续开发具体顺序与风险清单

### 10.1 阶段化开发路线图（严格分阶段推进与验收）

| 阶段 | 核心交付物 | 关键验收标准（Test Gate） |
| :--- | :--- | :--- |
| **第一阶段：项目架构设计（当前）** | 完成架构文档、环境核查、目录规划、协议定义与限制确认 | 用户审阅并确认技术路线（含 `.NET 8.0 LTS` 选型与官方 API 限制认知） |
| **第二阶段：基础 UI（macOS 风格壳与规范）** | 创建 `.sln` 与工程骨架；落实 Dark/Light 主题系统、字体图标字典、`WindowChrome` 标题栏（含 Win11 贴靠）、可折叠侧边栏、底部播放条与主要视图框架（含占位预览态，暂不接真实网络） | `dotnet build` 无错误；窗口缩放/贴靠布局正常；深浅主题热切换正常；无传统 WPF 默认控件残留 |
| **第三阶段：Apple Music 接入与授权** | 引入 WebView2 宿主与 `Web/` 文件映射；实现双向 JSON RPC 桥；完成 `Tools/TokenGenerator` 与设置页 Token 配置入口；跑通 `authorize()` 弹窗与 DPAPI 持久化 | 配置真实 Developer Token 后可弹出 Apple 官方登录页，成功返回授权态与 Storefront，重启软件可自动恢复登录状态，登出正常 |
| **第四阶段：播放器核心功能** | 接入 Search、Listen Now 推荐、Browse 榜单、Radio 电台、Album/Artist 详情页；打通播放控制、本地 60fps 进度插值、Queue 镜像与待播重排、以及合规歌词页面 | 搜索防抖准确、双击播放完整歌曲（需订阅账号）、切歌/进度拖拽/音量/循环随机一致、队列删除重排不打断当前曲目 |
| **第五阶段：个人资料库** | 接入 Library 视图（Songs / Albums / Artists / Playlists / Recently Added）、添加资料库、新建歌单、向歌单加歌、喜爱评分及搜索过滤 | 分页加载海量资料库不卡顿；向资料库或歌单添加后刷新与 Apple 官方端同步；明确提示不可删除云端项的限制 |
| **第六阶段：Windows 系统集成与优化** | 实现 `SmtcService`（`GetForWindow` + 封面缓存 + 禁用 WebView2 内置媒体键）、后台托盘/最小化播放选项、429 退避限流、虚拟化列表性能优化 | 键盘播放/暂停/上/下一曲键响应无重复跳歌；Windows 媒体浮窗正确显示歌名、艺人、封面与状态；长列表滚动内存稳定 |
| **第七阶段：编译与打包发布** | Release 配置优化、应用图标与版本元数据、独立 `win-x64` 发布（`dotnet publish`）、制作安装程序（Inno Setup 检测/引导 WebView2 Runtime）并执行全新环境测试 | 在干净路径安装运行稳定、无调试窗/硬编码路径、授权与播控全部通过 |

### 10.2 风险清单与缓解策略

| 编号 | 风险描述 | 严重度 | 触发原因 / 表现 | 缓解与应对方案 |
| :--- | :--- | :---: | :--- | :--- |
| **R1** | **WebView2 Widevine DRM 初始化失败导致仅能播 30 秒或报播放错误** | **高** | 系统策略禁用硬件加速、误加禁用沙盒启动参数、或使用精简版固定运行库缺少 CDM | 严格使用 Evergreen WebView2 Runtime；仅添加 `--disable-features=HardwareMediaKeyHandling`，禁止添加破坏 GPU/沙盒的开关；启动时捕获 `mediaPlaybackError` 给出明确诊断提示 |
| **R2** | **Apple 登录弹窗无法回传 Token（`window.opener` 丢失）** | **高** | `NewWindowRequested` 未调用 `GetDeferral()`、误在原 WebView2 打开或使用了不同 `UserDataFolder` | 子弹窗 `WebView2` 必须复用主实例的 `CoreWebView2Environment`，并采用 `GetDeferral()` + `e.NewWindow` 绑定模式 |
| **R3** | **媒体键冲突或双 SMTC 卡片** | **中** | Chromium 内核与 WPF SMTC 同时监听全局媒体键 | 显式设置 `--disable-features=HardwareMediaKeyHandling` 屏蔽内核捕获，统一由 C# `SmtcService` 调度 |
| **R4** | **Developer Token 过期或 `origin` 校验返回 `401`** | **高** | JWT 超过 6 个月上限，或签发时 `origin` 与虚拟域名 `https://app.applemusic.local` 不一致 | `TokenGenerator` 校验 `exp <= 15777000` 秒并默认写入对应 `origin`；客户端解析 `exp` 提前 7 天在 UI 预警 |
| **R5** | **频繁跨进程时间推送造成 UI 抖动或高 CPU** | **中** | MusicKit 播放中持续回调 `playbackTimeDidChange` | JS 侧节流（500ms）发送时间同步锚点，WPF 侧使用本地计时器平滑驱动进度条与歌词高亮 |
| **R6** | **Apple Music API 限流 (`429`) 或网络波动** | **中** | 快速滚动资料库分页或频繁输入搜索词触发限流 | 搜索框增加 `350ms` 防抖与 `CancellationToken` 取消旧请求；`HttpClient` 管道实现指数退避与 `Retry-After` 处理 |
| **R7** | **WPF `WindowChrome` 导致 Windows 11 贴靠或高 DPI 异常** | **中** | 自定义标题栏按钮未响应 `WM_NCHITTEST` 或多屏不同缩放比 | 在 `MainWindow` 完整实现 `WM_NCHITTEST` -> `HTMAXBUTTON` 坐标换算（含 DPI 缩放修正）并在清单启用 `PerMonitorV2` |
| **R8** | **缺少 Apple Developer 凭据阻断中期调试** | **低** | 个人开发者若无付费 Apple Developer 账号无法签发有效 Developer Token | 第二阶段 UI 完全不依赖凭据；第三阶段预留配置入口与测试诊断页，等待真实 Token 注入后即可验证 |

---

## 11. 官方技术文档参考链接

- **Apple MusicKit 概览**：https://developer.apple.com/musickit/
- **Apple MusicKit JS 官方文档**：https://developer.apple.com/documentation/musickitjs
- **Apple Music API 官方文档**：https://developer.apple.com/documentation/applemusicapi
- **Developer Token 生成与 ES256 签名规范**：https://developer.apple.com/documentation/applemusicapi/generating_developer_tokens
- **WebView2 本地虚拟域名托管 (`SetVirtualHostNameToFolderMapping`)**：https://learn.microsoft.com/en-us/microsoft-edge/webview2/how-to/local-content
- **WebView2 原生与网页双向消息通信 (`WebMessageReceived` / `PostWebMessageAsJson`)**：https://learn.microsoft.com/en-us/microsoft-edge/webview2/how-to/webmessages
- **WebView2 弹窗拦截 (`CoreWebView2.NewWindowRequested`)**：https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2.newwindowrequested
- **WebView2 API 参考总览**：https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/
- **Windows 系统媒体传输控件 (`SystemMediaTransportControls`)**：https://learn.microsoft.com/en-us/uwp/api/windows.media.systemmediatransportcontrols
- **WPF 自定义窗口框 (`WindowChrome`)**：https://learn.microsoft.com/en-us/dotnet/api/system.windows.shell.windowchrome
- **Windows 11 桌面应用贴靠布局支持 (`WM_NCHITTEST` / `HTMAXBUTTON`)**：https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/apply-snap-layout-menu
