# iOS 与 iPadOS 存量界面改造基准

先解决触控、批量退出和短视频遮挡。手机保留系统返回与标签栏，iPad 分栏突出当前任务。

## 改造前提与复用基线

**[公共守则与 Windows 参照](common.md#windows-参照)**　参照 Windows 详情页先给文字区留宽。iPad 和 iPhone 都按详情栏净宽、封面比例及字号决定是否并排，具体按 P1-03 执行。自绘内容区的标题、站点行和首卡共用 16 pt 起边，系统导航栏保留原位。同类边线取整误差不超过 1 个本端逻辑单位。

设计依据为[公共准则](../DESIGN.md)和[Apple 平台准则](../design/IOS.md)。从发现进入站点、搜索作品、打开详情、阅读或播放，再回到原列表。手机优先保证单手操作和系统返回，平板优先保证分栏中当前位置清晰、详情不被工具挤占。以下依据工作区 SwiftUI 源码，行号辅助定位，以符号为准。未运行模拟器或真机，验收条件供实现后执行。

- 路径均相对 `clients/apple/App/`。`../Park.xcconfig` 指定 iOS 15 起、设备族 1 和 2。`ParkApp.swift` 的 `ParkApp → ProtectedWindow → LibraryWindow` 持有主题、保护与导航。`libraryLayout` 在常规横向尺寸类别、高度非紧凑、宽度 ≥740 pt（辅助字号 ≥1024 pt）时分栏。保留 iOS 16+ 的 `NavigationSplitView` 和紧凑 `TabView` 内各自的 `NavigationStack`、15 的 `HStack` 与 `NavigationView` 回退、原四个标签和侧栏四组十项。按实际容器分配空间。
- `ParkDesignSystem.swift` 沿用 `ParkPalette` 的系统分组背景及卡片、`parkSeedColor`（0 跟随系统）、`ParkGap` 的 4/8/12/16/24/32 pt、`ParkRadii` 的 6/10/16/24 pt。正文用系统动态字体，SF Symbols 表动作，内容封面优先。只有当前首选动作实色，次级操作用系统菜单或无边框样式。保留 iOS 26 材质可用性判断。
- 修改限上述 App 视图。与 Mac 共用的字体、选中色和骨架只改一处，触控、弹层和导航分支用 `#if os(iOS)`。不改 `native/`、ParkCore、插件、存储、数据模型和非 UI 流程。不得绕开 `parkPanel`、`PrivacyCover`、`parkSheet`、无痕、模糊及屏蔽。文案走 `LibraryAccess.tr` 或已有 `tr` 闭包，新增键和占位符同步八语言，保留站点与用户原文。

## P0 · 保障关键操作

### P0-01 扩大详情标签和继续阅读按钮的触控范围

- **目标范围与代码锚点**　手机及平板。`SourceDirectory.swift:3463–3506` 的 `SiteDetails.tagValues`、`detailTags`，`HistoryShelf.swift:1009–1056` 的 `HistoryShelf.row`，`ParkApp.swift:2004–2043` 的 `LibraryWindow.resumeCard`。
- **现状问题**　多选标签只设 28 pt 最小高度和 4 pt 行距。历史列表的继续按钮只包一枚图标，续读卡展开的章节是纯文本按钮，都没有对齐 44 pt 的触控基线。
- **修改基准（具体设计方案）**　保留 28 pt 最小视觉胶囊，在背景和描边之后、按钮 label 内再设最小 44×44 pt 和矩形 contentShape。多选态用常驻等宽勾选槽区分选中。搜索、取消及展开章节同样至少高 44 pt。继续按钮独占尾部 44×44 pt，读屏名含“继续”和作品原名。
- **禁改边界**　保持标签个数、长度限制、搜索词和顺序、继续章节计算及批量选择分支。禁止用覆盖相邻行的透明层扩大点击。
- **验收标准**　320 pt 窄窗及 iPad 分栏中，检查相邻标签、继续和章节的可访问框均 ≥44×44 pt 且互不相交。点继续不进详情，点章节仅打开该章，超限标签仍禁用。

### P0-02 给下载多选保留退出和删除确认入口

- **目标范围与代码锚点**　手机及平板窄分屏。`DownloadQueue.swift:451–504` 的 `DownloadControls.body`，`ParkDesignSystem.swift:2117–2134` 的 `ParkAdaptiveToolbar`。
- **现状问题**　已选数量、忙碌指示、全选与取消固定在同一 HStack。下方队列动作能折行，上方退出操作没有同等回退，全选和删除还沿用默认命中尺寸。
- **修改基准（具体设计方案）**　选择态首行左侧已选数量用等宽数字，右侧取消始终可见，中间留 8 pt。按自然宽度容纳全选和忙碌位，放不下时把全选移至第二行首位，辅助字号默认移下。第二行用 ParkFlowLayout，依次放全选（如移下）、暂停、继续、破坏性删除。每个按钮命中 ≥44 pt，取消可用时排在 VoiceOver 数量之后。忙碌时沿用原禁用并保留占位。16+ 用 ViewThatFits，15 直接用两行结构。
- **禁改边界**　原样使用 selectable、selectedWorks、queueButton、busy 和 targets 快照，保留删除确认、停止后续删除和撤销。
- **验收标准**　在 320 pt、375 pt、iPad 1/3 窗口以俄语测 0、1、100 项。全选仅出现一次，取消不被截断，删除计数与确认页一致，取消确认后选中集不变。

### P0-03 让沉浸短视频在矮屏仍能收起简介

- **目标范围与代码锚点**　iPhone 横屏和 iPad 浮窗。`MovieReader.swift:925–1019,1061–1071` 的 `ShortVideoSequence.sequenceHeader`、`sequence`、`caption` 及 `VerticalMovieActions`（778 行）。
- **现状问题**　标题、简介和展开按钮叠在画面上，尾侧预留 76 pt、底部 80 pt，展开正文固定最高 96 pt。上方工具与下方文案独立布局，未按剩余高度限制整块文案。
- **修改基准（具体设计方案）**　只测量覆盖层内安全区。顶部工具、右侧动作和底部播放控制各留 8 pt 间隔，右侧至少保留 76 pt，底部至少 80 pt。常规高度标题和摘要各两行，展开按钮高 ≥44 pt。若上下工具间净高不足 200 pt 或进入辅助字号，缩为单行标题和已有展开按钮，点开用受保护的可滚动简介面板，顶部固定关闭。无简介只留标题。仅视频态隐藏文案和侧边操作。
- **禁改边界**　不重建 ShortMovieSurface 或 deck，不改自动连播、手势、播放状态和收藏评论条件。面板复用既有呈现与隐私规则，不自动发起播放。
- **验收标准**　以 844×390、390×844 和 600×400 pt 播放带长简介的演示条目，能展开并退出，返回、更多及进度拖动不被遮挡，拖动进度不切条，显隐不改变视频画框。

## P1 · 统一页面结构与交互

### P1-01 对齐发现页与域页的站点入口

- **目标范围与代码锚点**　手机与平板详情栏。`ParkApp.swift:4034–4104,4167–4268` 的 `HomeSiteGroups`、`domainPage`、`visibilityButton`。
- **现状问题**　发现站点入口用 24 pt 标志和 subheadline，域页用 26 pt 和 headline，域页另套 14 pt 内边距卡片。眼睛按钮已有 44 pt，旁边的站点入口、展开与进入域是 plain 文本，站点设置藏在长按内。
- **修改基准（具体设计方案）**　抽取一个站点行。沿用两页外层 16 pt 边界，域页移除单站卡片和额外 14 pt，组间 24 pt。行高至少 44 pt，24 pt 标志、8 pt 间距、headline 名称、向前箭头。末端保留有条件的预览按钮，并加 44 pt 更多菜单放站点设置，域页菜单保留预览开关。域标题在放不下展开和进入域时将这两个操作下移一行。使用原开关值提供开或关的读屏反馈。
- **禁改边界**　保留长按、展示设置、省流量模式下不加载预览、域展开顺序、站点跳转回调、domainSite 和滚动标记。
- **验收标准**　同站在两页标志和首封面起点与外边界对齐。320 pt 宽时不出现重叠，点菜单不进站。隐藏预览后返回仍隐藏，返回域页定位到原站。

### P1-02 将站点范围选择做成标准任务面板

- **目标范围与代码锚点**　iPhone、iPad。`AggregateSearchPage.swift:135–164,652–683` 的 `AggregateSearchPage.searchHeader` 与 choosing 面板，`ParkDesignSystem.swift:1951–1962` 的 `parkSheetDetents`。
- **现状问题**　范围面板在列表上放计数、底部放普通取消和应用，保存期间整块禁用而无进度。头部提交搜索的符号为向上箭头，与常见发送操作同形。
- **修改基准（具体设计方案）**　提交换为 magnifyingglass，保留原读屏名。范围面板继续用 parkSheet，内部 NavigationView 使用 stack 样式和 inline 标题，取消和应用分置 cancellationAction、confirmationAction。计数放 List 首节标题，失败提示在其下。保存时应用原位显示 ProgressView 并朗读保存中。16+ 正常高度调用 parkSheetDetents()，紧凑高度和辅助字号传 false，15 使用默认 sheet。
- **禁改边界**　不改输入法合成、唯一清空、搜索范围、排除草稿、应用条件、重查和禁止保存中下滑关闭的逻辑。
- **验收标准**　开面板后全关、修改、取消、重开、保存失败、重试各走一次。零站点和无变化时应用不可用，取消无写入，失败后仍可调整，成功只触发既有一次提交流程。

### P1-03 统一详情返回方向和宽栏首屏

- **目标范围与代码锚点**　手机、iPad 分栏。`SourceDirectory.swift:3533–3569,3601–3623,3765–3809` 的 `SiteDetails.detailHeading`、`detailHeader`、`details`，`ParkDesignSystem.swift:2339–2347` 的 `ParkBackButton`。
- **现状问题**　详情固定用 arrow.left，通用返回使用 chevron.backward。横向封面一律放标题上面，高度上限 300 pt，在宽详情栏仍占一整行。
- **修改基准（具体设计方案）**　将返回替换为 ParkBackButton，保持 close。以内层扣除页边距后的宽度 W 判断，W ≥700 pt 且非辅助字号时横向封面与标题并排，封面宽 min(320, 0.42W)，16 pt 间距，等比适配，标题区按阅读方向靠起端并顶对齐。横向封面在 W <700 pt 时上置。纵向封面在 W <340 pt 时上置，其余按原宽度并排。辅助字号一律上置。标题完整自适应，预览提示在主动作前，始终保留本地收藏和站点收藏的不同文字。
- **禁改边界**　不接管系统边缘手势，不改屏蔽、重试、翻译、长按完整标题、直播播放、站点权限和收藏回调。
- **验收标准**　比较 W=699/700 pt 两侧的布局，覆盖阿拉伯语。跨断点不重复标题和动作，译文增长可换行，返回图标随方向切换，屏蔽态无内容泄漏。

### P1-04 让历史筛选适应分屏

- **目标范围与代码锚点**　手机、平板。`HistoryShelf.swift:887–918` 的 `HistoryShelf.body`，`ParkDesignSystem.swift:2171–2227` 的 `ParkSearchCapsule`。
- **现状问题**　搜索下的内容范围和站点菜单固定并排，末尾还有 Spacer。长站点名与辅助字号使两个菜单竞争同一行，没有分行路径。
- **修改基准（具体设计方案）**　保持搜索一行。两个 Picker 使用 menu 样式，水平自然宽度之和加 12 pt 不超出可用宽时并排，否则按范围、站点上下排列，行距 4 pt，命中高 ≥44 pt。16+ 用 ViewThatFits 比较首选行的固有宽度，15 和辅助字号直接纵排。选值最多两行并给出完整 accessibilityValue。
- **禁改边界**　保留 scope、source、query 及原 onChange，禁止因重排触发清选或清空历史。
- **验收标准**　用超长站点名从 1024 pt 缩到 375 pt，菜单可操作，值与可见记录不变。主动换范围后才按原逻辑复位站点。无匹配仍能清除筛选。

### P1-05 统一站内与书库的标题字体和筛选选态

- **目标范围与代码锚点**　手机、平板，共享 Apple 组件。`ParkDesignSystem.swift:1024–1075,1264–1359,1670–1741` 的 `ParkFilterPill`、`ParkBookText`、`ParkTileLabel.caption`、`ParkWorkRow`，`FavoriteShelf.swift:789–803` 的 `ShelfControls`。
- **现状问题**　普通作品格和行标题显式指定 serif，收藏与历史使用系统字体。筛选胶囊调用默认 seed，和读取 parkSeedColor 的主按钮取色路径不同，浅色种子下不能只用着色文字标记选择。
- **修改基准（具体设计方案）**　卡标题改 .subheadline.weight(.medium)，行标题 .body.weight(.medium)。保留书衣及阅读正文衬线。筛选胶囊显式读取 parkSeedColor，选中底用 defaultAccent(scheme, seed: seed)，文字和勾用 onAccent 同参，未选用 surfaceHigh 与 onSurface。单选预留 16 pt 勾位，多选保留方框，保持已有隐藏粗体测宽。
- **禁改边界**　不改 RemoteText、翻译、标题行数、类别标识或用户偏好，不全局替换衬线。
- **验收标准**　同一条目在站内、收藏、历史的普通标题无衬线，书衣仍保留衬线。系统、浅黄、深蓝强调色下选中前后宽度相同，正文对比 ≥4.5:1，VoiceOver 读选中。

### P1-06 让 iPad 侧栏和发现页各自说明当前位置

- **目标范围与代码锚点**　iPad 常规宽窗、窄分屏及 iPhone 横竖屏。见 `ParkApp.swift:1714–1749,2049–2109,2230–2261` 的 `LibraryWindow.libraryLayout`、`discoveryHeader`、`discoveryActions` 和 `section`。
- **现状问题**　16+ 分栏在侧栏导航标题和发现内容首行各写一次 HentaiPark。搜索、订阅和更多跟随发现页整体滚动，到下方站点时要先回到顶部才能用这组工具。
- **修改基准（具体设计方案）**　仅在 iPad 的 16+ 分栏发现根页把品牌留给侧栏。详情栏用本地化“发现”作为唯一页标题，放在滚动区外的固定工具行，字号 title2.bold，水平边距 16 pt，上下各 8 pt，底部系统 Divider。将现有 discoveryActions 移到行尾，先测带文字版，容不下时切图标版，刷新仍在更多内。标题加图标版仍放不下或辅助字号时标题独占首行，工具另起一行。紧凑窗口和 15 的兼容分栏保留原滚动品牌头。进入非发现根页后移除固定行。
- **禁改边界**　不得再包一层 NavigationStack，不改变侧栏折叠、通知路由、域选择、滚动标记和刷新回调。沿用原 HomeShelfViewport 对实际滚动区的测量。
- **验收标准**　iPad 常规宽窗同时展开两栏时只显示一处品牌。滚到第十站仍可直接搜索，返回后原站可见。切到窄分屏只保留一组工具和原四标签，横屏紧凑高度的 iPhone 不展示分栏工具行。

## P2 · 打磨视觉与反馈

### P2-01 对齐书架加载和最终内容

- **目标范围与代码锚点**　手机和平板。`ParkApp.swift:4318–4388` 的 `HomeFeedPreview`，`ParkDesignSystem.swift:958–1006,1310–1341` 的 `ParkShelfSkeleton`、`ParkSkeletonPulse` 与 `ParkTileLabel`。
- **现状问题**　shelfWidth 按直播无外置标题计算高度，调用骨架和真实卡片时却未传 liveMode 和 live，两者仍按普通卡预留文字。无封面音声实际是紧凑横卡，普通骨架无法表达这一形态。
- **修改基准（具体设计方案）**　按 `site.category == "live"` 给 ParkShelfSkeleton.liveMode 和 ParkTileLabel.live 同步赋值。直播标题改为封面内底部单行白字，黑色 65% 遮底，左右 8 pt，按钮保留完整作品名作为读屏标签。普通站沿用当前宽度与 12 pt 间距。仅当已有同范围预览可确定为全无图音声时，复用 252 pt（辅助字号 300 pt）横卡骨架，44 pt 图标位与两条短线。未知封面状态沿用通用骨架。
- **禁改边界**　只改发现和域页调用点，不改站内直播布局。不为推断样式请求详情，不动分页哨兵、快照有效性、失败重试、省流量模式与作者数据。
- **验收标准**　直播加载前后无空白标题带，真实标题仍可被读屏获取。未知音声不请求额外数据。开启减弱动态效果后骨架静止，局部重试不替换其他站点。

### P2-02 为降低透明度提供实色表面

- **目标范围与代码锚点**　iPhone、iPad。`ParkDesignSystem.swift:1872–1921,2229–2239` 的 `ParkGlassBackground`、`ParkSurfaceCardModifier`、`ParkSearchCapsule.SearchFieldSurface`。
- **现状问题**　旧系统路径把 ultraThinMaterial、半透明卡色与描边叠加，搜索框另走版本分支。这两个表面没有显式按降低透明度统一到同一实色。
- **修改基准（具体设计方案）**　在这两个 modifier 的最外层读取 accessibilityReduceTransparency。开启时直接用 ParkSurfaceCardModifier，面板沿用传入圆角，搜索用 22 pt。增强对比度开启时以系统 separator 画 1 pt 内描边。关闭时保留既有版本路径。
- **禁改边界**　不改变系统导航材质、内容模糊、搜索焦点、点击或输入处理，避免重复套边框。
- **验收标准**　浅色和深色分别切换两项辅助设置，开启降低透明度后背景图案不透出，搜索框高度、光标及清空热区不变，恢复后无双描边。

## 验收走查

在 iOS 15 兼容路径和 16+ 分别跑一遍，另验 26+ 材质。使用演示站点，记录 320×568、390×844、844×390、iPad 768×1024 和 1194×834 pt 及分屏。跨 739/740 pt 时同时记录尺寸类别。普通模式从发现滚到中段，搜索、进入详情、切换窗口尺寸、返回，检查仍在原组且未重复请求或写入。无痕只检查现有隐私边界内的状态。验证浅深色、阿拉伯语、VoiceOver 和外接键盘，分别保存首屏、失败与返回证据到仓库根 `test/`。
