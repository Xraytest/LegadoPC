# 架构说明

## 1. 总览

```
┌──────────────────────────── LegadoPC.App (WPF, net9.0-windows) ───────────────────────────┐
│ MainWindow（左侧导航 + 视图容器）                                                          │
│  ├─ BookshelfView   书架（卡片/列表、继续阅读、分组、导入、拖拽）                          │
│  ├─ ExploreView     发现（书源 → 分类 → 分页结果 → 详情预览）                              │
│  ├─ SearchView      搜索（多源并发、增量合并、来源切换、历史、加入书架）                   │
│  ├─ RssView         订阅（三栏：订阅源 / 文章列表 / 阅读面板）                             │
│  ├─ SourcesView + SourceEditWindow（JSON 编辑、格式化、校验、测试步骤）                    │
│  ├─ ReplaceRulesView + ReplaceRuleEditWindow（规则 CRUD、测试、导入导出）                  │
│  ├─ SettingsView + TtsSourceEditWindow（HTTP TTS 服务管理/测试/试听、主题、排版、网络、缓存/备份）
│  ├─ ReaderWindow    阅读器（自绘标题栏、FlowDocument 分页/滚动、目录/设置抽屉、书签、HTTP TTS 朗读条/高亮跟随）
│  └─ 对话框           BookDetailWindow / SourceSwitchWindow / BookmarksWindow / RuleHelp…   │
│ Services: ThemeManager（调色板）、MediaPlayerAudioPlayback（WMF）、ImageLoader（封面/图片缓存）│
└───────────────────────────────────────────┬───────────────────────────────────────────────┘
                                            │
┌──────────────────────────── LegadoPC.Core (net9.0) ───────────────────────────────────────┐
│ Rule/     AnalyzeRule（规则引擎） · AnalyzeUrl（URL/请求选项） · HtmlAnalyzer（CSS/XPath/  │
│           传统索引） · JsonPathEngine · JsEngine（Jint + java/cookie/cache 绑定） ·         │
│           RuleAnalyzer（&&/||/%% 平衡切分、{{}} 内嵌） · HtmlFormatter                      │
│ Http/     HttpService（超时/重试/压缩/Cookie/编码检测） · CookieStore（可持久化 Cookie 罐） │
│ Services/ WebBookService（搜索/发现/详情/目录/正文） · LibraryService（书架/目录缓存/正文  │
│           调度/离线缓存/换源） · LocalBookService（TXT/EPUB） · SearchService（并发合并）   │
│           ReplaceProcessor + ReadContentFormatter（净化/简繁/段落） · BookSourceTester ·   │
│           RssService（RSS/Atom/JSON Feed） · BackupService（ZIP 备份） · ChineseConverter  │
│ Tts/      HttpTtsSource · TtsTemplate/HttpTtsRequestBuilder · HttpTtsService（请求/校验/缓存）│
│           TtsTextSplitter · TtsPlaybackController（队列/预取/重试/定时/自动续章）           │
│ Storage/  DataStore（JSON 原子写入 + 章节/封面/图片缓存）                                   │
│ Models/   BookSource + 规则对象、Book、BookChapter、SearchBook、ReplaceRule、Rss*、Settings │
│ Utils/    UrlUtils（相对地址/编码）、EncodingUtils（GBK/GB18030/UTF 检测）、文本工具        │
└───────────────────────────────────────────────────────────────────────────────────────────┘
```

依赖方向单向：`App → Core`。Core 不引用任何 WPF/Windows 专用程序集（简繁转换通过 `kernel32!LCMapStringEx` P/Invoke，仅在 Windows 运行）。

## 2. 规则引擎（对齐 Legado）

- **规则切分** `RuleAnalyzer.SplitRule`：按 `&&`、`||`、`%%` 在括号/引号之外做平衡切分；`InnerRuleBraces` 支持 `{{js}}`、`{$jsonpath}` 嵌套替换（平衡花括号并正确处理 `{{…}}` 双括号）。
- **SourceRule**：与 Legado 一致的模式识别顺序 —— `@CSS:`、`@@`、`@XPath:`、`@Json:`、JSON 内容或 `$.`/`$[` 自动 JSON、`/` 开头 XPath、默认 HTML；`@put:{...}` 变量声明；`{{}}` / `@get:{}` / `$1..$9` 参数化规则在 `MakeUpRule` 中求值；`##regex##replacement[###]` 替换（第四段为仅保留首个匹配）。
- **HTML 解析** `HtmlAnalyzer`：
  - CSS 选择器使用 Fizzler（HtmlAgilityPack）；支持 `:eq()/:first/:last` 兜底；
  - Legado 传统语法：`class.x`、`tag.x`、`id.x`、`text.x`、`children`、`@` 链式；索引 `.0`、`.-1`、`!0` 排除、`[0,2]`、`[a:b:c]`、`[-1:0]` 反向；
  - 末尾取值：`text`（jsoup 风格空白规整）、`textNodes`、`ownText`、`html`、`all`、任意属性、`abs:` 绝对化；`script/style` 元素 `text` 返回原始文本（用于脚本内嵌 JSON）。
  - XPath：HtmlAgilityPack 原生 XPath，并处理 `…/text()` 与 `…/@attr` 结尾写法。
- **JSONPath** `JsonPathEngine`：`$`、`.prop`、`['prop']`、`[n]`、`[-n]`、`[*]`、`[a,b]`、`[start:end:step]`、`..recursive`、`[?()]` 过滤（`== != > >= < <= =~`、`&& || !`、括号、字符串/数字/正则字面量）。输出语义对齐 Legado（多结果返回数组）。
- **JavaScript** `JsEngine`（Jint 4，纯 .NET 解释器，无浏览器）：
  - 每次求值新建引擎并先执行 `source.jsLib`；超时 8s、语句上限 200 万、内存上限 128MB；绑定 `result`、`src`、`baseUrl`、`book`、`chapter`、`source`、`title`、`key`、`page`、`nextChapterUrl`；
  - `java`：`ajax/ajaxAll/get/put/base64Encode/base64Decode/md5Encode/md5Encode16/timeFormat/htmlFormat/encodeURI/decodeURI/log`；`cookie`：`getCookie/setCookie/replaceCookie/deleteCookie`；`cache`：`get/put/delete`。
  - JSON 结果以 `JSON.parse(<json>)` 注入为原生 JS 对象，`<js>…</js><js>…</js>` 链式访问对象属性与 Legado 的 NativeObject 语义一致。
- **URL 解析** `AnalyzeUrl`：`@js:`/`<js>` 与 `@result` 拼接、`{{js}}`、`<1,2,3>` 分页、`,{JSON}` 选项（`method/headers/body/charset/retry/type/webJs/webView/js`）、GET 查询串按 RFC3986 保留已编码片段、POST 表单/JSON/XML 请求体与编码、相对地址解析。
- **WebBookService**：完整移植 Legado 的搜索（含搜索结果即详情页 `bookUrlPattern`）、发现、详情、目录（`nextTocUrl` 单页串行/多页并发、`-`/`+` 反转、`formatJs`、去重）与正文（`nextContentUrl` 单页串行/多页并发、`replaceRegex` 全文替换、空正文检测）流程。

## 3. 网络与数据

- `HttpService`：HttpClient + 自动解压（gzip/deflate/br）、重定向、请求超时与重试；自研 `CookieStore` 按域/路径匹配并持久化 `cookies.json`，`Set-Cookie` 解析支持 `Domain/Path/Expires/Max-Age/Secure/HttpOnly`。
- 编码检测 `EncodingUtils`：响应头 charset → BOM → `<meta charset>` / XML 声明 → 严格 UTF-8 校验 → GB18030 回退；注册 `CodePagesEncodingProvider`（模块初始化器）以支持 GBK/GB18030/Big5。
- 书源 JSON 兼容：`FlexibleObjectConverter<T>` 让规则字段既可反序列化对象、也可反序列化其字符串形式；序列化使用无转换器的普通设置，避免递归。
- `DataStore`：所有 JSON 采用临时文件 + 原子 `File.Move` 写入；损坏文件自动备份 `.corrupt`；章节缓存 `chapters/<sha1(bookUrl)>/{index}.txt` + `toc.json`，封面/正文图片缓存 `covers/<sha1(url)>.img`。
- 本地书籍：TXT（默认 3 组章节正则、前言章节、无标题长文按 ~4000 字在换行处分节）；EPUB（`container.xml → OPF → manifest/spine`，优先 NCX 次选 EPUB3 `nav`，提取正文、图片与封面，正文图片引用改写为本地缓存绝对路径）。

## 4. 阅读器实现

- **渲染**：`FlowDocument` + 原生 `FlowDocumentPageViewer`（自定义无工具栏模板，仅保留 `DocumentPageView` 分页宿主）与 `FlowDocumentScrollViewer`。段落：首行缩进 `TextIndent`、两端对齐、`LineHeight = fontSize × 行高倍数`、段后距、可选加粗；图片解析为 `BlockUIContainer` 并异步加载（本地或网络缓存）。
- **主题**：`ApplyReaderPalette` 由 5 套预设（纸墨/素白/护眼/羊皮/夜间）或自定义背景/文字颜色计算完整调色板并覆盖窗口级资源（BgWindow/BgSurface/BgText/Accent 等），阅读器内所有原生控件随主题联动；按背景亮度自动切换深/浅强调色。
- **进度与恢复**：进度以章内千分比 `durChapterPos` 持久化；页模式通过 `MasterPageNumber/PageCount` 计算，滚动模式通过内部 `ScrollViewer` 偏移计算。恢复采用 `_restorePending` + 80ms 轮询（最多 30 次/等排版稳定）在页数就绪后 `GoToPage`，期间屏蔽 `OnPagePropertyChanged` 写回，完成后落盘实际进度；排版/字号/主题/模式变化后同样保持当前位置。
- **状态保存**：翻页/章节切换/关闭时更新 `durChapterIndex/Title/Pos/Time` 并 `UpsertBook`；`Window_Closing` 写入 `ReadingSession` 阅读时长；关闭时取消所有加载与缓存任务。
- **自动缓存**：正文加载后后台 `CacheChaptersAsync` 缓存后续 N 章（设置可调 0–15），失败静默不打断阅读。
- **书签**：以章节 + 千分比定位，支持添加/就近移除、列表跳转/删除。
- **朗读（HTTP TTS 服务，不使用系统语音）**：
  - `TtsTextSplitter` 把文档纯文本段落按中英文标点切分为句子（保留原文偏移；跳过空白/纯标点；超长句按软分隔符或上限 120 字切分）。
  - `HttpTtsSource`（`tts_sources.json`）配置服务：`url`/`method`/`body`/`header`/`contentType`/`timeoutSeconds`/`enabled`，兼容 Legado `HttpTTS` 的 `id/name/url/header/contentType` 等字段；`TtsTemplate` 用 Jint 求值 `{{speakText}}`、`{{speakSpeed}}`、`{{encodeURIComponent(...)}}`、`{{JSON.stringify(...)}}` 等模板，`EncodeUrl` 对中文/空格做 UTF-8 URL 编码且不二次编码已编码片段。
  - `HttpTtsService` 发起请求（GET/POST、JSON/表单/文本请求体、默认 Content-Type），校验响应：拒绝 `application/json`、`text/*`、`*xml*`/HTML 错误响应并转述服务端消息；支持可选内容类型正则；按魔数识别 WAV/MP3/M4A/WMA（拒绝 OGG/FLAC 并提示）；网络/5xx 自动重试；音频按 SHA1 键落盘 `cache/tts/`（LRU 上限 256MB）。
  - `TtsPlaybackController`（Core，与音频设备解耦）：句子队列播放、预取后续句（同一句按章节/序号/语速去重）、暂停/继续（含缓冲中暂停）、停止、上一句/下一句、语速/音量/自动续章/预取数实时调整、定时停止（15/30/60 分钟）、单句失败重试≤1 次后跳过、连续 5 次失败进入 Error、章节末尾调用 `nextChapterLoader` 自动续章、全部读完进入 Completed。事件：`ProgressChanged`（当前句序号/总数/句文本/状态）、`StateChanged`、`Notice`（重试/失败/定时结束）。
  - `IAudioPlayback` 抽象音频后端；生产实现 `MediaPlayerAudioPlayback`（WPF `MediaPlayer`，Windows Media Foundation 原生解码 MP3/WAV/M4A/WMA，所有调用与 `MediaEnded/MediaFailed` 事件封送到 UI 线程并用播放 token 隔离过期事件）；测试注入假实现，无需音频设备。
  - 阅读器集成：TTS 迷你控制条（底部浮层：状态/服务名/句进度、上一句、暂停/继续、下一句、下一章、停止、语速 −/+、定时）、当前句高亮（按段落偏移拆分 Run 并设置背景，主题切换自动重算高亮色）、自动翻页/滚动跟随（按文档字符偏移估算页/滚动位置并同步阅读进度）、章节自动续读（加载下一章后重建高亮）、手动换章时保持朗读并从新章节开始、关闭/排版重建时正确取消或恢复高亮。
- **全屏**：Win32 `MonitorFromWindow/GetMonitorInfo` 获取当前显示器像素边界并换算 DIP，配合 `WindowChrome` 实现无边框全屏。
- **点击切页与阅读菜单（v1.2.0）**：在 `ContentArea` 上用 Preview 鼠标事件做命中判定（不依赖覆盖层，不遮挡错误面板/滚动条，且可通过 8 DIP 位移阈值区分单击与拖选）：`PreviewMouseLeftButtonDown/Up` 记录并判定有效单击（排除 Button/ScrollBar/TextBox 等交互控件与双击），`HandleContentTap(x,width)` 按横向比例分区——左 30% 上一页、右 30% 下一页（滚动模式改为上下翻一屏），中部 40% 打开/关闭 `ReaderMenuOverlay`；抽屉打开时点击正文仅收起抽屉。`PreviewMouseRightButtonUp` 在正文区域切换同一菜单并屏蔽默认右键菜单。阅读菜单为居中卡片 + 半透明遮罩（`Panel.ZIndex=20`，点击遮罩关闭、卡片阻止冒泡、`Esc`/`M` 关闭，卡片最大高度随窗口自适应并可滚动）。v1.2.1 重做样式为分区布局：头部（图标/标题/书名·章节·章进度·本章百分比）、常用操作 4×2 磁贴（目录、书签列表、添加/移除书签、阅读设置、切换主题、全屏、缓存后续、返回书架）、章节（上一章/下一章宽按钮）、**朗读（HTTP TTS 服务）控制区**（实时状态行、服务下拉框、开始/暂停/继续、上一句、下一句、停止、定时、语速 −/+ 及 speakSpeed 说明）、底部操作提示。朗读控制区操作时菜单保持打开，状态经 `UpdateReaderMenuTts` 随 `UpdateTtsUi`/进度回调实时同步；切换服务会以当前阅读位置重启朗读；顶栏 `⋯` 按钮与快捷键 `M` 也可切换菜单。

## 4b. 阅读进度实时同步（v1.3.0）

- **服务端（ali01 外部服务）**：部署于 ali01 `https://47.114.118.194:18500` 的 legado-sync 同步服务（HTTPS + 自签证书指纹钉扎 + Bearer 密钥；源码与部署脚本不随公开仓库分发）：`/progress` 快照/推送（按 `chapterTime` 新者胜出）、`/events` 长轮询（更新即时唤醒）、`/status`、`/health`；记录以 `sha1(NFC(去空白小写(书名))|NFC(去空白小写(作者)))` 为键，`chapterPos` 统一为章内千分比 0..1000。
- **PC 端** `LegadoPC.Core.Sync`：`ProgressSyncClient`（HttpClient、证书 SHA-256 指纹钉扎、Bearer、长轮询）+ `ProgressSyncService`（启动快照合并、仅推送服务端缺失或本机更新的书、长轮询循环、去抖 600ms 推送、指数退避重连、`ManualSyncAsync`/`TestConnectionAsync`、自设备记录跳过）。`ReaderWindow` 在翻页/滚动/进度条/TTS 跟随/换章/关闭时 `NotifyLocalProgress`；订阅 `RemoteProgressApplied` 后同章调用 `ApplyRemotePermille` 跳到最近页、换章走 `LoadChapterAsync`（保留远端 `chapterTime`、`_restoreKeepsTime` 防止恢复计时被刷新）并 Toast 提示；打开书时不刷新 `durChapterTime`，应用远端进度时不回推。`MainWindow` 收到远端进度更新后刷新书架；`SettingsView` 新增「阅读进度实时同步」卡片。
- **手机版（Android，`reference/`）**：`help/sync/ProgressSyncClient`（OkHttp + X509 指纹钉扎 TrustManager）与 `ProgressSyncManager`（长轮询循环/去抖推送/快照合并/pending 千分比持久化）；`ReadBook.saveRead` 落盘后上报（`durChapterPos` 字符偏移 ÷ 章节正文长度 → 千分比），`applyRemoteProgress` 应用远端换章/定位，`applyPendingSyncPos` 在章节排版前把千分比换算为字符偏移；`BackupConfigFragment` 设置页新增同步分区。详见 `SYNC.md`。

## 5. 界面与验证

- 全部视图基于 WPF 原生控件与自定义 `ControlTemplate`（按钮、输入框、下拉框、开关、胶囊筛选、菜单、提示），无第三方 UI 库、无 Web 内容。
- `ThemeManager` 在窗口级切换浅色/深色调色板（DynamicResource），跟随系统时监听 `SystemEvents.UserPreferenceChanged`。
- 关键控件带 `AutomationProperties.AutomationId` 与可访问名称，供沙箱离屏 UI 测试定位（不依赖桌面 UI 自动化）。
- 图标：`Segoe MDL2 Assets` 字体字形；应用图标为脚本生成的多尺寸 ICO（16–256px，32 位 DIB）。
