# macOS 桌面存量界面改造基准

先解决窄窗导航、键盘确认和右键选择。选择、悬停、键盘焦点各有独立的视觉反馈。

## 改造前提与复用基线

**[公共守则与 Windows 参照](common.md#windows-参照)**　参照 Windows 的分组表单与工具栏。侧栏和详情栏各自对齐，表单内同组说明共用起边，同行控件尾边对齐。使用原生 Form、菜单和键盘焦点。同类边线取整误差不超过 1 个本端逻辑单位。

设计依据为[公共准则](../DESIGN.md)和[Apple 平台准则](../design/IOS.md)。`clients/apple/Park.xcconfig` 声明 macosx、最低 12.0、关闭 Mac Catalyst。以下路径相对 `clients/apple/App/`。依据工作区源码审查，未在 Mac 运行。重点验证连续调整窗口、鼠标右键、键盘与菜单的一致性。

- `ParkApp.swift` 的 `ParkApp` 通过 WindowGroup 和 Settings 分别装配 `ProtectedWindow`、`MacSettingsScene`。保留 `DesktopActivation`、主窗口关闭选项、菜单栏恢复、Dock 行为、各窗口活动判定、锁屏和 `PrivacyCover` 对画面及辅助功能树的保护。模态内容继续经 `parkSheet`。严禁在窗口标题暴露作品名。
- 沿用 `LibraryWindow`、`LibraryCommands` 和 `LibraryWindowActions.resolve`。保留 ⌘1–4、⌘F、⌘R、⌘[、⌘, 及页面命令优先级。主导航常规宽度 ≥740 pt 使用 13+ 的 NavigationSplitView（侧栏 190/220/270 pt），12 使用 205 pt 兼容侧栏。保留特殊字号的 1024 pt 门槛。
- `ParkDesignSystem.swift` 沿用 `ParkPalette` 系统窗口色、控件色、分隔线及种子强调色，`ParkGap` 取 4/8/12/16/24 pt，页边距 16 pt，`ParkRadii.small` 为 10 pt。选择有勾、焦点有环、主操作最多一个，浏览内容占主体。共享标题和筛选样式只实现一次。特有控件密度和键鼠行为限 `#if os(macOS)`。
- 只改 SwiftUI / AppKit 呈现。不修改 `native/`、ParkCore、插件协议、存储、身份、无痕与非 UI 任务。用 `LibraryAccess.tr` 或注入的 `tr`，新增键和占位符同步八语言。站点名称和用户输入保留原文。

## P0 · 保障关键操作

### P0-01 窄窗保持导航文字可辨

- **目标范围与代码锚点**　主窗口紧凑布局。`ParkApp.swift:1193,1909–1941,1998–2001` 的 `LibraryWindow.sectionPicker`、`compact` 与 `librarySections`。
- **现状问题**　四个图文按钮等分宽度，每项水平内边距合计 24 pt，标签固定一行。进入窄窗后没有文字容纳判断，且胶囊占整行。
- **修改基准（具体设计方案）**　仅替换根页面的 sectionPicker。使用原生 segmented Picker，四项用本地化纯文字，selection 仍绑定现有 selection，最大宽 480 pt，水平居中，上下 8 pt。若四项固有宽度加 32 pt 大于容器，切为显示当前值的 menu Picker，靠前对齐。13+ 用 ViewThatFits 和 fixedSize 测量，12 用隐藏的等内容测量视图回传宽度。
- **禁改边界**　保留 choose、已存路由和阅读位置。详情继续只显示原返回路径，禁止另建标签状态。
- **验收标准**　在可达到的窄窗和 739/740 pt 边界用俄语、阿拉伯语验证。四个入口无省略，⌘1–4 与控件选中一致，缩放后仍在原分区。

### P0-02 让范围编辑能用键盘完成或取消

- **目标范围与代码锚点**　聚合搜索弹层。`AggregateSearchPage.swift:652–683` 的 `AggregateSearchPage` 站点选择，参照 `DownloadQueue.swift:893–942` 的 `DownloadCategorySheet`。
- **现状问题**　范围选择在普通 HStack 放取消与应用，没有显式绑定默认和取消键。整个面板保存时禁用，按钮上没有进度。
- **修改基准（具体设计方案）**　保留标题计数与 Toggle 列表，面板最小 360×300 pt，理想 480×440 pt，外边距 16 pt。底部右对齐取消、应用，间隔 8 pt，分别绑定 .cancelAction 和 .defaultAction。保存中在按钮前显示 small 进度，应用与取消均禁用，错误在操作行上方换行。
- **禁改边界**　维持 count 和 excluded 的禁用条件、原异步保存、失败草稿和禁止保存中关闭。不得全局拦截 Return 或 Escape。
- **验收标准**　用键盘切换一项后 Esc 返回，范围未变。零项或未修改时 Return 不提交。网络延迟下连按只提交一次，失败可重试。关闭内层后仍在搜索面板。

### P0-03 让下载网格也支持右键选择

- **目标范围与代码锚点**　下载页网格和列表。`ParkApp.swift:2448–2503` 的 `LibraryWindow` 下载项，`FavoriteShelf.swift:641–664` 的 `DownloadSelectionGesture`，`DownloadQueue.swift:296–312,451–484` 的 `DownloadRowSelectionMenu` 与 `DownloadControls`。
- **现状问题**　网格未多选时只挂 LongPressGesture 与辅助动作，列表才收到右键批量选择菜单。桌面上两种布局启动同一任务的方法不同。
- **修改基准（具体设计方案）**　macOS 可选项在两种布局都挂 DownloadRowSelectionMenu，使用同一条“批量选择”，保留辅助动作。取消桌面长按竞争，右击只显示菜单。选择时显示勾选和已选数，Esc 沿用取消按钮，结束后焦点回到启动项，项目已移除则回列表。
- **禁改边界**　保留 pendingDeletion、busy 和 selecting 条件，不改变正常单击封面与标题的 DownloadTileAction、删除范围和确认。
- **验收标准**　对同一下载项切换两种布局，右击不打开，执行菜单仅勾该项，Esc 退出不删除。待删除与忙碌项不可启动多选。

## P1 · 统一页面结构与交互

### P1-01 让独立设置窗口的选择与筛选可追踪

- **目标范围与代码锚点**　`ParkApp.swift:1046–1134,5002–5019` 的 `MacSettingsScene.lookup`、`sidebarLabel`、`detailPane` 与 `AppleSettingsForm`，macOS 12 和 13+。
- **现状问题**　搜索只过滤左栏 matches，右侧仍用原 section。当前项不在结果中时，右侧没有对应的左栏选中行。12 的 plain 按钮本身没有选中装饰。
- **修改基准（具体设计方案）**　把当前分组标题固定在右侧表单上方，headline，左右 16、上下 8 pt。搜索不匹配当前分组时在标题下显示次级说明“当前分组不在搜索结果中”，清空即消失。12 在当前项前预留 16 pt 勾位并标记 isSelected，13+ 沿用 List 选中。保持原 680×480 pt 最小尺寸。
- **禁改边界**　不自动切换 section，不销毁正在编辑的表单，不改保存时机、匹配规则和独立窗口保护。
- **验收标准**　编辑一项，输入无匹配词，原编辑值与标题保留，左侧报告没有结果。清空后原项高亮，键盘选择另一项才切换内容，失焦保护不露标题。

### P1-02 让键盘焦点在检索与结果间可见

- **目标范围与代码锚点**　主窗与搜索面板。`ParkDesignSystem.swift:2171–2239` 的 `ParkSearchCapsule`、`SearchFieldSurface`，`AggregateSearchPage.swift:135–165,491–495` 的 `AggregateSearchPage.searchHeader`。
- **现状问题**　TextField 使用 plain，外壳不读取已有 fieldFocus，默认卡片边框与聚焦态相同。搜索按钮为向上箭头，在桌面上缺少文字提示。
- **修改基准（具体设计方案）**　沿用 32 pt 最小高度。在 SearchFieldSurface 外按 fieldFocus 加 2 pt 系统 keyboardFocusIndicatorColor 内环，使用独立不拦截事件的 overlay，非焦点沿用默认边线。提交图标改 magnifyingglass，添加本地化 help。清空后保持输入焦点。
- **禁改边界**　不增加第二个清空按钮，保留输入法合成、onClear、首次聚焦和菜单命令对当前窗口的限制。
- **验收标准**　⌘F 进入搜索后只有输入框显示焦点环。Tab 到提交按钮时环消失，Shift+Tab 返回。中文输入法确认候选不重复提交，锁屏后命令不穿透。

### P1-03 给作品入口提供鼠标与键盘反馈

- **目标范围与代码锚点**　站内网格、聚合搜索、收藏。`ParkDesignSystem.swift:1647–1666` 的 `ParkWorkCard`，`AggregateSearchPage.swift:821–827` 的 `SearchResultSection.result`，`FavoriteShelf.swift:388–510` 的 `ShelfWorkGrid`。
- **现状问题**　三处使用 plain 按钮，内容标签未定义统一悬停轮廓。聚合搜索无详情时直接输出相同内容，单凭封面难判断能否打开。
- **修改基准（具体设计方案）**　给可执行按钮复用一个 Mac 视图修饰器。悬停时在内容内缘画 1 pt separatorColor 轮廓和 6% 主文字色底，圆角 10 pt。键盘焦点优先，画 2 pt 系统焦点环。禁用及无详情的静态结果无悬停和焦点装饰。多选勾选始终独立，所有装饰不拦截鼠标。
- **禁改边界**　不改变上下文菜单、收藏更新、封面请求、懒加载、控件身份和列表单击语义。
- **验收标准**　鼠标横过可用、禁用和无详情三项，仅可用项响应。打开完整键盘控制，Tab、空格可操作，右键仍能显示原菜单，悬停不改变网格尺寸。

### P1-04 让图像拖入区域在放下前后保持稳定

- **目标范围与代码锚点**　反搜。`ReverseImagePage.swift:472–511,551–616` 的 `ReverseImagePage.imagePicker` 和双栏内容。
- **现状问题**　空态按图标文字加 26 pt 上下留白决定高度，选中图片固定高 220 pt。宽窗口右侧空态重复左栏标题和解释，拖入反馈只有底色及线宽变化。
- **修改基准（具体设计方案）**　空态与预览统一最小高 220 pt。拖入可接收时展示 tray.and.arrow.down 和“松开以选择图片”，描边 2 pt，离开恢复，已选预览保持 scaledToFit。内容宽 ≥760 pt 时右侧空态仅显示结果图标与“反搜结果将在这里显示”，左侧保留帮助及上传警告。窄窗只显示一次选图和服务。
- **禁改边界**　不改变文件类型、pendingDrop、图片处理、裁剪、上传确认、服务选择和结果排序。拖放不得自动上传。
- **验收标准**　在内容宽 759/760/1000 pt 分别拖入、移出、放下演示图片，左栏服务区起点在普通字号下不跳动，只有明确提交才出现上传确认。

### P1-05 按桌面列表密度呈现章节目录

- **目标范围与代码锚点**　阅读器目录。`NovelReader.swift:230–277` 的 `ReaderChapterDirectory`，`ParkDesignSystem.swift:2171–2227` 的 `ParkSearchCapsule`。
- **现状问题**　章节行与触屏共用最小 44 pt，面板最低高 320 pt，还要容纳标题、查找和倒序。长目录可见的条目有限。
- **修改基准（具体设计方案）**　仅桌面把标签最小高调至 28 pt，列表 defaultMinListRowHeight 设 32 pt，行内上下各 2 pt。标题两行后尾部省略并加完整 help，当前章勾位固定 16 pt。搜索控件保留 32 pt，目录面板理想 520×540 pt、最小仍为 420×320 pt。
- **禁改边界**　不变更章节身份、查找、倒序、定位、阅读偏移和取消处理。
- **验收标准**　单行演示章节在理想高度至少显示 9 项。倒序后当前章仍居中或受首尾限制，清空查询能找回勾选，Esc 不切章。

## P2 · 打磨视觉与反馈

### P2-01 收敛普通标题与选择颜色

- **目标范围与代码锚点**　站内与收藏。`ParkDesignSystem.swift:1024–1075,1264–1359,1728–1741` 的 `ParkFilterPill`、`ParkBookText`、`ParkTileLabel.caption` 和 `ParkWorkRow`。
- **现状问题**　普通标题也指定 serif。筛选胶囊使用未传种子的 defaultAccent，和未读数显式使用 seed 的方式不一致。
- **修改基准（具体设计方案）**　共享实现将卡标题设 .subheadline.weight(.medium)，行标题 .body.weight(.medium)，衬线保留给书衣和阅读正文。胶囊以 parkSeedColor 调用 defaultAccent 与 onAccent 配对填色，单选常驻 16 pt 勾位，多选保留方框。桌面维持 34 pt 最小高度。
- **禁改边界**　不覆盖系统强调色跟随，不改书衣排版、翻译、分类名或分类选择。
- **验收标准**　切换系统、浅黄与深蓝种子，选中有勾且宽度不变，选中正文对比 ≥4.5:1。普通作品与书库标题字族一致。

### P2-02 避免进度和撤销通知互相盖住

- **目标范围与代码锚点**　主窗口。`ParkApp.swift:840–853,901–909` 的 `BrowserProgressBanner`、`ProtectedWindow`，`ParkDesignSystem.swift:510–535,538–600` 的 `ParkToastHost`、`ParkToastBanner`。
- **现状问题**　浏览进度固定距底 80 pt，另一个 overlay 的 Toast 距底 16 pt，可包含多行反馈和另起一行的撤销。两者没有按实际高度协调。
- **修改基准（具体设计方案）**　主窗口只使用一处底部 overlay，VStack 间隔 8 pt，下边距 16 pt。上方进度不接收点击，下方保留原 Toast，最大宽 460 pt。仅在两者同时出现且总高超过窗口内容高 1/3 时把进度缩为带辅助名称的 small 指示器。
- **禁改边界**　保留 Toast 中心实例、计时、撤销与焦点暂停、无痕重置和隐私覆盖顺序。搜索 sheet 不重复显示主窗进度。
- **验收标准**　用多行反馈和进度同时测试，两者不交叠，能键盘撤销一次，关闭进度不移动下方通知，受保护窗口失焦后两者均不可见也不可读。

## 验收走查

分别在 macOS 12 和 13+ 运行。以 720×540、1024×700、1440×900 pt 为目标窗口，低于系统最小值记录实际可达值。用演示数据在两个主窗口和独立设置间切换，交替操作 ⌘F、⌘[、返回书架、右键选择、取消、最小化与恢复。复核仅前台可见窗口响应，列表锚点与筛选保留。覆盖浅深色、增强对比度、减弱动态效果、VoiceOver 与完整键盘控制。记录平台版本、窗口实际内容尺寸和前后截图到根 `test/`，共享代码同时回归 iPhone、iPad。
