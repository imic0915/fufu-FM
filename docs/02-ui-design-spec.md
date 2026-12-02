# Apple Music Desktop — 第二阶段 UI 设计规范（macOS Apple Music 基准）

> 本文档依据第二阶段开发要求编写，在正式实现 XAML 样式与控件前确立统一、严格的视觉与交互规范，确保应用整体还原 **macOS 原生 Apple Music** 桌面客户端体验，而非 Windows Fluent Design 或传统桌面软件界面。

---

## 1. 设计基准与原则

- **唯一主要视觉基准**：macOS Sequoia / Sonoma 版 Apple Music 桌面端。
- **核心理念**：内容优先（专辑封面与排版为核心）、极简中性背景层次、克制的 Apple 红强调色、极细 `1px` 分割线、轻盈无压迫感的悬浮反馈。
- **明确禁止**：
  - 禁止大面积亚克力（Acrylic）/ 云母（Mica）毛玻璃背景。
  - 禁止使用传统 WPF 默认灰色控件、厚重立体阴影或高饱和度渐变。
  - 禁止将导航降级为 iOS 底部 Tab 栏。

---

## 2. 颜色系统（Color Tokens）

所有颜色均通过 `Dark.xaml`（默认）与 `Light.xaml` 提供语义化 `SolidColorBrush`，严禁在页面 XAML 中硬编码颜色值。

| 语义键名 | Dark（默认） | Light | 使用场景 |
| :--- | :--- | :--- | :--- |
| `BgSidebarBrush` | `#232325` | `#F5F5F7` | 左侧固定导航栏底色 |
| `BgContentBrush` | `#1C1C1E` | `#FFFFFF` | 中央内容区主画布底色 |
| `BgTitleBarBrush` | `#1C1C1E` | `#FFFFFF` | 内容区上方统一工具栏 |
| `BgElevatedBrush` | `#2C2C2E` | `#F2F2F7` | 卡片占位、搜索框、右键菜单、弹层 |
| `BgElevatedHoverBrush` | `#3A3A3C` | `#E5E5EA` | 卡片按钮悬停、菜单项悬停 |
| `BgPlayerBarBrush` | `#252527` | `#FAFAFC` | 底部固定播放控制栏 |
| `BgPlayerCenterPillBrush` | `#2E2E30` | `#EFEFF4` | 播放栏中间当前曲目胶囊信息区 |
| `BgDrawerBrush` | `#202022` | `#F9F9FB` | 右侧滑出式待播队列/歌词侧面板 |
| `BorderHairlineBrush` | `#38383A` | `#E5E5EA` | 1px 极细区域分割线与卡片描边 |
| `AccentRedBrush` | `#FA243C` | `#FA233B` | Apple Music 主强调红 |
| `AccentRedHoverBrush` | `#FF3B53` | `#E81E35` | 强调红悬停态 |
| `AccentRedSubtleBrush` | `#26FA243C` | `#1AFA233B` | 侧边栏选中行 / 胶囊浅红底色 |
| `TextPrimaryBrush` | `#F5F5F7` | `#1D1D1F` | 主标题、歌名、当前高亮歌词 |
| `TextSecondaryBrush` | `#98989D` | `#6E6E73` | 艺人名、专辑副标题、未高亮歌词 |
| `TextTertiaryBrush` | `#636366` | `#AEAEB2` | 曲目编号、时间、禁用图标、空状态补充 |
| `RowHoverBrush` | `#12FFFFFF` | `#0A000000` | 歌曲列表行与导航项悬停底色 |
| `RowSelectedBrush` | `#1FFFFFFF` | `#14000000` | 歌曲列表行选中底色 |
| `BadgeExplicitBgBrush` | `#48484A` | `#D1D1D6` | `E`（Explicit）标识底色 |
| `CloseHoverBrush` | `#D9363E` | `#E03E3E` | 窗口关闭按钮悬停柔和提示色 |

---

## 3. 字体层级（Typography）

统一字体回退链（`AppFontFamily`）：
`SF Pro Display, SF Pro Text, Segoe UI Variable, Segoe UI, Microsoft YaHei UI`

| 样式键名 | 字号 | 字重 | 行高/字距定位 | 适用位置 |
| :--- | :--- | :--- | :--- | :--- |
| `TextPageTitleStyle` | `28px` | `Bold` | 紧凑标题感 | Listen Now / Browse / Radio / Library 主页标题 |
| `TextDetailTitleStyle` | `26px` | `Bold` | 多行允许换行 | Album / Playlist / Artist 详情页主标题 |
| `TextSectionHeaderStyle` | `19px` | `Bold` | 模块区块标题 | 最近播放、为你推荐、热门歌曲等分组标题 |
| `TextSidebarGroupStyle` | `11px` | `SemiBold` | 弱化分组标签 | 侧边栏 `Apple Music`、`资料库` 分组头 |
| `TextNavItemStyle` | `13px` | `Medium` | 清晰利落 | 侧边栏导航项文字 |
| `TextCardTitleStyle` | `13px` | `SemiBold` | 单行超长省略 | 专辑/歌单卡片主标题 |
| `TextCardSubtitleStyle` | `12px` | `Regular` | 单行超长省略 | 卡片艺人/描述副标题 |
| `TextBodyStyle` | `13px` | `Regular` | 列表主信息 | 歌曲行标题、设置项标题 |
| `TextCaptionStyle` | `11px` | `Medium` | 等宽数字对齐 | 播放时间 `01:24`、歌曲时长、状态徽章 |
| `TextLyricsActiveStyle` | `24px` | `Bold` | 清晰视觉重心 | 歌词当前行（支持字体缩放倍乘） |
| `TextLyricsInactiveStyle` | `20px` | `SemiBold` | 降低对比度权重 | 歌词未高亮行 |

---

## 4. 图标规范（SF Symbols 风格线性矢量）

- 所有图标定义在 `Resources/Icons/SfStyleIcons.xaml`（`StreamGeometry` 资源）。
- 默认尺寸基准 `16x16` 或 `18x18`（大按钮按比例缩放），线条风格采用简洁等宽圆角轮廓与实心播放/暂停关键状态切换。
- 图标通过 `Foreground` / `Fill` 绑定当前主题画刷，在深色/浅色主题切换时自动更新，不使用静态 PNG 图标。

---

## 5. 间距与圆角系统（Spacing & CornerRadius）

- **网格间距步进**：以 `4px` 为基数（`4 / 8 / 12 / 16 / 20 / 24 / 32`）。
- **页面主内边距**：内容区左右留白 `32px`（中/窄窗口下自动收窄至 `20px`），上下区块间距 `28px`。
- **卡片网格间距**：卡片横向间距 `18px`，纵向行距 `24px`。
- **圆角规范**：
  - 专辑/歌单大图封面：`8px`（详情页大图 `10px`~`12px`）。
  - 列表小封面缩略图：`4px`~`6px`。
  - 侧边栏选中项与按钮：`6px`~`8px`。
  - 搜索框胶囊：`8px`。
  - 圆形播放控制钮 / 艺人头像：`50%`（正圆）。
  - 右键菜单 / 弹出层：`10px`。

---

## 6. 窗口与页面布局规范

### 6.1 主窗口浮层架构（macOS 26/27 胶囊播放栏基准）

1. **左侧悬浮圆角侧边栏 (`216px` 展开 / `64px` 折叠)**：
   - 以独立圆角卡片（`CornerRadius="12"`、`Margin="8,8,0,8"`）纵向通顶悬浮于窗口左侧。
   - 顶部集成品牌标识与折叠按钮；主体分组依次为：主导航（`搜索`、`主页`、`新发现`、`广播`）、`资料库`（含 `置顶项目 Pins`、`最近添加`、`艺人`、`专辑`、`歌曲`）、`播放列表`（`所有播放列表`、`喜爱的歌曲`），底部固定个人账号入口。
2. **右侧全出血滚动内容画布 (`*`) + 悬浮顶部胶囊控制栏 (`52px`)**：
   - 内容滚动区域贯通整个右侧窗体高度，首屏顶部与底部预留透明留白（`Top 62px / Bottom 98px`），向下滚动时专辑封面与列表会自然从顶部控制胶囊与底部播放胶囊下方穿过。
   - 左上角为半透明圆角胶囊后退/前进按钮；右上角为快速搜索、主题切换、设置与极简 Windows 窗口按钮（支持 `WindowChrome` + `WM_NCHITTEST` `HTMAXBUTTON` Windows 11 贴靠布局）。
3. **底部居中悬浮胶囊型播放控制栏 (`PlayerBarControl`, `56px`, `CornerRadius="28"`)**：
   - 居中悬浮于内容区底部（距底边 `14px`），采用半透明深/浅高光描边胶囊与柔和投影。
   - 内部横向三段式布局：左侧播控按钮（随机、上一首、播放/暂停、下一首、循环）、中央圆角曲目胶囊（封面、歌名、艺人/专辑与内嵌式细进度条及喜爱按钮）、右侧快捷控制（歌词、队列、全屏、静音及紧凑音量条）。
4. **右侧悬浮圆角抽屉 (`316px` / `340px`)**：
   - 队列抽屉与歌词侧面板以圆角卡片形式悬浮停靠在右侧画布，不遮挡底部播放胶囊。

### 6.2 响应式窗口断点

| 窗口宽度区间 | 布局响应策略 |
| :--- | :--- |
| `>= 1100px`（宽窗口） | 完整 `220px` 侧边栏，内容左右边距 `32px`，支持展开右侧队列抽屉 |
| `820px ~ 1099px`（中等窗口） | 紧凑侧边栏（`190px`）或自动微缩内容左右边距至 `20px` |
| `< 820px`（窄窗口） | 侧边栏自动切换为 `60px` 仅图标导轨（仍可手动点击展开） |
| 全屏播放模式 | 平滑覆盖中央与侧边栏，呈现左右分栏的沉浸式 `NowPlayingView`（左封面+控制，右同步歌词/队列） |

---

## 7. 控件状态与动画规范

- **页面转场**：`180ms` `CubicEase(EaseOut)` 透明度淡入（`0.85 -> 1.0`）+ 轻微纵向位移（`8px -> 0`）。
- **按钮与卡片反馈**：`120ms` 背景色/透明度过渡；卡片悬停浮现右下/左下圆形播放与更多按钮（`150ms` 淡入）。
- **歌曲列表 (`SongRow`)**：
  - 悬停态：行底高亮，左侧曲目序号切换为红色/白色播放三角按钮，右侧浮现红心喜爱与 `...` 菜单按钮。
  - 双击整行：触发播放命令更新底部播放栏与当前曲目状态。
  - 右键点击：弹出统一圆角 `ContextMenu`（立即播放、插播下一首、添加到队列末尾、查看专辑、查看艺人、添加到资料库等）。
- **滚动条 (`ScrollViewer`)**：默认隐形极细设计，仅鼠标进入滚动容器时显现 `6px` 圆角滑块。
