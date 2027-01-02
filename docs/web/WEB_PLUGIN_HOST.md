# Web 插件宿主

文中的 `apps/`、`packages/`、`scripts/` 均相对于 `clients/web/`。参见[插件协议](../SOURCE_API.md)和[验证方法](ACCEPTANCE.md)。

Web 宿主遵循共享插件协议。`feed` 是合法分类；插件可同时实现 `videos` 和 `webVideo`。`album`、频道订阅和更新订阅分别声明。`media.scope` 支持 `session`。修改协议适配时，同步类型定义、JSON Schema、校验和运行时转换。生成索引后仍需验证受影响的站点能力。

内置站点和官方站点共用官方更新渠道。第三方站点只能由同一仓库或原直链更新。预览和安装都检查来源，回滚也受安装检查约束。来源冲突时保留原站点及其私有数据。

链接识别在独立工作线程中执行清单的 `linkPatterns` 和 `idPattern`。每次请求的匹配预算为 1 秒，每个 API 进程最多同时处理 4 批匹配。取消或超时后终止对应线程。

API经SourceCatalog/SourceOperations调用SourceHost；source-runner为独立受限Node进程，插件和共享SDK在QuickJS WASM执行。JSON-RPC不注入Node、宿主函数、文件系统、进程或原生网络对象；保留内存、栈、超时、Node permission、请求取消、池上限、空闲回收、崩溃与进程退出释放。可信安装校验SHA、版本、实际inspect manifest，使用不可变包和事务日志恢复/回滚。

启动时 `bootstrapBundled` 只负责首次注册。随后 `SourceOperations.upgradeBundled` 逐个检查已有包。只有没有独立安装来源、候选版本严格高于当前版本、没有新增权限且上一个版本不高于当前版本的包才自动升级。安装沿用原来的摘要、清单、兼容性验证和事务，保留停用状态。主动回滚后，可在站点管理中手动审阅再更新。回滚按已登记的 SHA-256 校验脚本，按共享 SDK 的规则补全旧选择项的 `values`，再完整比较清单。

执行截止由宿主为每个RPC签入deadlineAt，并与宿主取消定时器使用同一预算（上限300秒）；runner校验该字段，执行与pending jobs使用最早在途请求截止，不按任意1秒片段截断合法解析。冷启动通过 `bootstrapBundled` 基于可信 `source-index.json` SHA-256 校验一次性注册内置插件，避免百余次子进程派生。QuickJS 运行时配置 256MiB 堆和 2MiB 栈上限，通过宿主 ICU 桥接完整支持 `TextDecoder` 多字符集（UTF-8、GBK、GB18030、Big5、Shift_JIS、EUC-JP 等）、原生 `atob`/`btoa` 及 `crypto.getRandomValues`/`randomUUID`，并使用安全的参数句柄传递替代字符串拼接 `evalCode`。引擎实际中断事实一旦触发即锁存并回收进程，返回可重试TIMEOUT，不能被SDK捕获后变为PARSE；取消请求通过 `abortInvocation` 即时释放槽位。

网络权限分开处理：

- homepage是展示/发布入口，不要求属于来源Cookie域。原生公开请求可访问插件解析出的其他公网HTTPS目的地，支持发布页、候选过滤及公开上游解析；插件自己的业务身份检查仍执行。Cookie自动读写及导入仅限manifest.domains；外部请求不获得来源Cookie罐。插件为公开上游显式生成的请求头独立于Cookie自动导入，重定向统一执行方法/正文转换与非敏感头白名单，不依赖秘密头名称黑名单。
- 原生每次及每跳检查HTTPS、无用户凭据/非标准端口、全部DNS结果的公网属性，TLS连接钉扎已检查IP；保留时间、响应/解压大小及取消限制。公开跨域不授予浏览器导航、文件系统或进程权限。
- 登录、验证及站点浏览器会话继续按来源和登录导航声明约束。网页播放使用服务端实际webVideo返回的目标、navigationDomains/frameDomains建立独立临时context；不要求将当次目标复制到静态Cookie域。主框架与子框架分别检查；当次session媒体只对该播放器的媒体/图片/XHR子请求开放公网资源，其他子资源仍按临时声明边界检查。不导入或导出来源账号/Cookie；弹窗、下载、WebSocket、service worker继续阻断。
- 图片按服务端实际插件输出建立不透明授权，可来自公开HTTPS CDN。media.scope=session按实际videos节点、清单及逐跳重定向派生临时资源链，不使用固定CDN域代替本次授权。静态media.domains仍约束非session媒体。前端只提交authorizationId/稳定资源身份，不能自行声明URL、scope或域名。

媒体token绑定会话、source、稳定资源tuple及最长5分钟TTL；HLS主/子清单、MAP、分片、密钥重写为不透明子资源。插件format=hls支持text/plain/octet-stream和无扩展名的合法清单，必须校验EXTM3U及大小；声明格式不能让任意文本变成媒体。播放与下载均按已验证的最终清单地址解析相对URI；逐跳校验及跨源头部剥离不关闭；GET/HEAD/Range、图片解密/格式检查和20MiB限制保持。`playback-origin`专用x-*头经实际返回节点的WeakMap context绑定，只发给初始媒体origin；复制对象不能新造context。上下文、临时URL、密钥不进入实体、检查点、默认备份或日志。断开请求、锁定/注销/关闭服务会中止活动传输，来源停用/宿主释放/TTL撤销context。

播放优先videos。仅双能力且videos返回UNSUPPORTED时进入webVideo；HTTP、NETWORK、PARSE、AUTH/LOGIN、VERIFICATION/CLOUDFLARE、TIMEOUT、CANCELLED均显示原错误。原生解析未成功时不签发原生播放授权；前端切换/卸载先停止原播放器和请求。下载独立调用videos，不回退网页。远端网页返回同源画面、实际Opus音轨、状态与有限控制；不能捕获的音轨明确失败。网页关闭、断流、锁定、注销、版本变化和服务退出释放context，未领取5秒、领取后空闲90秒释放。

文章按type=article分发，browseLayout仍只有list/grid。真实detail的有序blocks/tagLinks严格校验并仅在有界内存缓存，不存正文或短期媒体地址；作品/收藏/历史持久化摘要和稳定进度。图片通过opaque授权；视频块只保留稳定ID，播放时重新调用videos(articleId,mediaId)，切换和离页释放。

相册只调用subscription.media(scope,{page,cursor})，scope为target、feed/options/common或search/keyword/filters/common，绝不回退subscription.posts或chapter。完整媒体保留稳定ID、presentation、日期、原站预览/锁定语义和跨页合并/order；游标绑定来源不可变包、范围与实例会话，重复上游游标明确失败。附件经subscription.mediaChunk按128KiB对齐读取，逐块校验，单项512MiB/缩略图2MiB，宿主控制缓存路径及原子完成，取消清理part；资源描述及秘密引用不持久化。

network.confirmation仅执行声明的gate/ready、checkbox、成年日期与确认动作；成功后检查requiredCookies，失败/取消释放浏览器。真实外站、私人账号、挑战与实体设备条件分别记录，受控HTTP和后台自动化不能替代这些条件。

## 浏览器会话和排队

同一站点的浏览器文档请求按顺序执行。轮到请求时才读取 Cookie，成功后合并本次变化并等待写入完成，再处理下一次读取。已有会话只在插件清单、来源地址和 Cookie 快照匹配时复用。排队与浏览器加载共用调用时限，取消后立即退出等待队列。不同站点可并发执行。

宿主合并同名 Cookie 或收紧安全属性后，仅向原上下文确认已保存的快照。再次使用前先停止旧文档，再装入本站快照。若同时有账号或凭据变更，不把新凭据交给旧页面。上一份同源文档已经完成访问确认、目标仍具备声明的全部必要 Cookie 时，后续同源 HTML GET 可直接访问目标。目标页仍检查验证状态、确认层、正文和必要 Cookie。

文档和媒体资源各自使用独立的上下文池。每个执行器最多保留 8 个空闲文档上下文和 4 个空闲资源上下文，空闲 60 秒后释放。容量不足时先回收最久未使用的空闲页。带凭据的封面请求按站点、来源地址和 Cookie 快照隔离，合并时只检查图片源地址适用的 Cookie。宿主沿用原有的站点私有存储，不把浏览器用户目录写入备份。

普通浏览器 GET 或 HEAD 读取收到同源 HTTP 429 和有效的 `Retry-After` 时，首个响应仍交给插件处理。冷却期间后续同站同源读取返回 `RATE_LIMITED`，不自动重放。该记录只保留在执行器内存中，最长 10 分钟，最多 64 条，释放站点时清除。

## 人工验证和重读

检测到验证组件后，页面可以在原调用时限内继续加载。超过原先的 10 秒交互窗口后只观察页面变化，不增加交互次数。若仍需验证，宿主会为返回验证状态预留约 1 秒。明确的防火墙拒绝直接结束读取。

站点读取与人工验证共用挑战检测。已渲染的页面按当前 DOM、组件可见性和站点声明的正文选择器判断。静态 HTML 仅解析有限样本，不执行页面脚本。明确的挑战响应头、挑战文档和防火墙拒绝优先于组件判断。人工提交要求同一份成功加载的站内 HTTPS 文档连续两次通过检查，间隔 500 毫秒。验证框消失后仍会检查访问确认层、正文选择器和当前地址适用的必要 Cookie。

从公开读取进入人工验证时，宿主在内存里关联站点、插件版本、方法、参数摘要和受阻地址。用户确认后先合并站点 Cookie，再将符合条件的同源标签页切到空白页，清掉第三方 Cookie 并装入宿主合并后的本站快照。旧窗口标识随即失效。当前实例会话可在 15 秒内用相同读取和地址领取一次无请求体的浏览器 GET，按普通读取权限重新访问原地址。结束后销毁上下文，不把标签页存储导出给插件或其他设备。超时、取消、锁定、注销、更新插件或更改凭据均会阻止复用。未领取时仍可按通常方式使用已合并的站点会话。

## 重定向与媒体凭据边界（AUDIT-001、AUDIT-018）

原生请求、浏览器代理与资源传输共用transport-policy。301/302仅POST转GET，303除HEAD外转GET；转换时移除正文及内容头。307/308与保留方法的301/302不会跨origin重放正文或非GET/HEAD。同源有副作用重放必须显式followRedirects。跨origin仅保留User-Agent、Accept、Accept-Language、Accept-Encoding、Range、Cache-Control、Pragma，所有其他头移除；原生链一旦跨origin，后续跳转不再从来源Cookie罐重新注入凭据，即使目标也在domains中。直接请求授权账号域、同origin合法跳转仍保留Cookie。目标每跳重新检查HTTPS、公网DNS/IP钉扎及权限，最多5跳，取消关闭响应。

受控浏览器会话共享 Chromium 实例与隔离 Context 池，通过本地 `browser-tunnel` 钉扎公网目标连接，完整保留 Chromium 原生 TLS（JA3/JA4）与 HTTP/2 指纹以通过 Cloudflare 等反爬校验，同时在 CDP 层校验逐跳目标域名、OAuth 受控弹窗域名及声明的 `wss://` 端点；在[实例网络](../../clients/web/DEPLOYMENT.md#实例网络)中打开“允许 TUN Fake-IP”后（Local 模式默认打开），兼容本地 TUN 代理网关的 Fake-IP 地址段（`198.18.0.0/15`、`2001:2::/48`）及 HTTP/SOCKS5 远端 DNS 解析。页面重导航时已关闭子target不再执行关闭操作，避免清理竞态中断新导航。

原生媒体和图片均不自动读取或写入来源Cookie，不附加账号Authorization，也不自动制造Origin/Referer。显式Origin必须精确为来源声明域的HTTPS origin；仅Referer可使用media.referrerDomains的例外。图片Origin/Referer使用来源域和imageNetwork.domains，不继承原生media例外。原生专用x-*头须声明playback-origin并来自实际插件返回节点，仅初始媒体origin可接收。跨origin、授权刷新、HLS密钥/分片、Range和下载不扩大权限。来源账号网络与登录浏览器保留各自合法Cookie行为。具体兼容性取决于浏览器、部署环境和目标站点的实际要求。



声明式确认由共享confirmPage执行：先校验并填写声明控件，再定位确切按钮，通过浏览器真实点击等待导航稳定。只有文档变化后才允许下一阶段确认，同一文档不重复副作用；未声明字段、非安全同源动作及私网目标仍拒绝。页面导航导致上下文销毁属于网络执行失败，不冒报插件解析错误；主动取消和截止超时保留原分类。受控确认场景与真实公开来源分别处理，人工挑战完成后仍需按页面提示重试原操作。

浏览器网络请求区分origin会话预热与目标内容：符合条件的同源HTML GET在目标文档完成确认并消费已加载页面，目标异步gate/ready仍有界等待。首页不必具有目标的业务就绪标记；确认已导航到目标时直接复用，并在首次目标传输保留允许的请求头。POST、HEAD、API敏感头、base64和资源请求保持fetch语义，不为通过门控重放副作用；资源凭据隔离不随文档导航分支扩大。

原生请求统一补缺省User-Agent，按大小写无关检查保留插件显式值。整合浏览器工作器从已锁定Playwright的Chromium元数据生成桌面UA，原生、普通与持久化受控浏览器使用同一身份，不硬编码浏览器版本或额外启动探测浏览器。独立SourceHost未整合浏览器时使用公开软件标识。媒体、图片、直播与模型流共用缺省头规则，但不因此导入来源账号、Cookie或跨源授权；公开UA与敏感凭据的重定向策略仍分开处理。
