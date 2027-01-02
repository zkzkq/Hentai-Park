## 中文

### 新功能

- 各端可查看站点诊断结果，按首页、搜索、详情、封面、正文、章节和媒体能力定位失败环节。
- 站点支持声明多个受控网络端点，用户可调整优先顺序并保留原有站点配置。
- 设置、书库、详情、阅读器和播放控制在手机、平板、桌面与 Web 窗口中按可用空间自适应布局。
- 软件更新、插件更新、站点验证和受限插件状态在各端提供更清晰的入口与反馈。

### 改进

- Android、Apple、Linux、Web 和 Windows 统一优化导航、设置搜索、作品卡片、详情操作、阅读器和媒体播放布局。
- 章节、短视频和直播播放支持更稳定的选集、连播、全屏和进度定位，窄窗口会按实际可见控件重新排列。
- 站点管理支持批量检测、分批加载、端点选择、验证重试和更安全的权限提示，保留已安装站点的会话与偏好。
- 更新备份、下载、离线阅读、屏蔽规则、翻译和无障碍反馈，补齐八种语言的新增文案。

### 修复

- 修复网络端点切换、重定向、证书错误和取消操作可能触发错误重试的问题。
- 修复插件版本不兼容时仍被执行、更新或误判撤回的问题。
- 修复窄窗口、横屏、双页阅读、设置搜索和输入法组合状态下的布局跳动与重复操作。
- 修复站点检测、阅读进度、下载恢复、媒体线路和详情操作在失败或返回后状态不一致的问题。

### 插件更新

- 更新 85 个官方插件，补充端点、诊断、访问限制和站点能力声明，并同步提升脚本与索引版本。
- Pixiv、MissAV、E-Hentai、哔咔漫画、X、Reddit、myfans.jp 及其他站点改进搜索、详情、媒体、作者或登录后的内容访问。

### 注意事项

- 首次启动新版后，部分站点会显示诊断或验证入口。请按原站权限完成操作，取消验证不会自动重放请求。
- Web 实例升级前请保留现有 Compose 文件与环境变量，确认新版网络和账号设置后再切换部署模板。

## English

### New

- View site diagnostics on every client and identify failures in feeds, search, details, covers, chapters, text, or media.
- Sites can declare multiple controlled network endpoints. Choose their priority while keeping existing site settings.
- Settings, libraries, details, readers and playback controls adapt to the available space on phones, tablets, desktop windows and Web.
- Software updates, plugin updates, site verification and restricted-plugin states now have clearer entry points and feedback.

### Improvements

- Navigation, Settings search, work cards, detail actions, readers and media layouts are more consistent across Android, Apple, Linux, Web and Windows.
- Episode lists, autoplay, fullscreen and progress positioning are more reliable for chapters, short videos and live streams. Narrow windows rearrange controls using their measured width.
- Site management supports batch checks, incremental loading, endpoint selection, verification retry and clearer permission prompts while preserving installed sessions and preferences.
- Backup, downloads, offline reading, block rules, translations and accessibility feedback are updated, with new text synchronized across eight languages.

### Fixes

- Fixed incorrect retries after endpoint changes, redirects, certificate errors or cancellation.
- Fixed incompatible plugins being executed, updated or incorrectly reported as withdrawn.
- Fixed layout jumps and duplicate actions in narrow windows, landscape mode, two-page reading, Settings search and text composition.
- Fixed inconsistent state after site checks, reading progress changes, download recovery, media route failures and returning from detail actions.

### Plugin updates

- Updated 85 official plugins with endpoint, diagnostics, access restrictions and capability declarations, and synchronized script and index versions.
- Pixiv, MissAV, E-Hentai, Pica, X, Reddit, myfans.jp and other sites improve search, details, media, creator pages or signed-in content access.

### Notes

- Some sites show a diagnostics or verification entry after the first launch. Complete the action on the original site when required. Cancelling verification does not replay the request.
- Keep the existing Compose file and environment variables before upgrading a Web instance. Check the new network and account settings before switching templates.
