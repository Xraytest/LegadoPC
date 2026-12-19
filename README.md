# 开源阅读 · Legado PC

把 [Legado / 开源阅读](https://github.com/CCSSNE/legado)（Android 小说阅读器）的核心能力，以 **原生 Windows 桌面软件** 的形式重新实现。

- **技术栈**：C# / .NET 9 / WPF（Windows Presentation Foundation），界面与排版使用 WPF 原生控件与 FlowDocument 渲染；朗读通过 HTTP 请求 Web TTS 服务获取音频，由 WPF MediaPlayer（Windows Media Foundation）播放。
- **不使用任何类 Web 技术**：没有 Electron、WebView2、Tauri、CEF 或浏览器内核，也不使用 HTML/CSS/JS 编写界面（书源规则里的 JavaScript 由纯 .NET 的 Jint 解释器执行，与浏览器无关）。
- **平台**：Windows 10 / 11（x64），无需 Android 环境。
- **许可证**：GNU GPL v3（与上游 Legado 一致），规则语义与部分算法移植自 Legado（原仓库源码快照保存在 `reference/legado-android/` 供对照，只读参考）。

---

## 功能一览

| 模块 | 能力 |
| --- | --- |
| **书架** | 网格 / 列表视图、封面缓存、继续阅读横幅、置顶、书架分组（自定义标签）、分组筛选、关键字筛选、多种排序、拖拽导入 TXT/EPUB、移除（不删除本地文件） |
| **本地书籍** | TXT（UTF-8 / UTF-16 / GBK / GB18030 自动识别，章节正则切分，无标题长文自动分节）、EPUB（OPF 元数据、NCX / EPUB3 Nav 目录、正文与图片提取、封面） |
| **书源** | 完整 Legado 书源 JSON（对象或字符串两种规则写法均可）、启用/停用、分组筛选、搜索、新建/编辑 JSON 编辑器（格式化、还原、复制）、**书源测试**（搜索 / 发现 / 详情 / 目录 / 正文 逐步校验与耗时）、文件 / 剪贴板 / 网址导入、导出、规则速查说明 |
| **搜索** | 多书源并发搜索（线程数可调）、结果增量合并（同名同作者合并来源标签，可点击切换来源）、精确/包含匹配排序、搜索历史、取消搜索、加入书架、详情预览 |
| **发现** | 按书源浏览 `exploreUrl` 分类（`名称::地址` 或 JSON 数组 / JS）、分类切换、翻页、封面卡片、详情预览与加入书架 |
| **阅读器** | 仿真翻页与上下滚动两种模式、FlowDocument 高质量中文排版（首行缩进、两端对齐、行高/段距/字号/字体/版心宽度/加粗）、5 套配色 + 自定义背景/文字颜色、目录抽屉（搜索 / 缓存标记）、阅读设置抽屉、进度滑块与页码/百分比、自动缓存后续章节、书签（添加/移除/列表跳转/删除）、简繁转换（Windows NLS）、快捷键、全屏（F11）、阅读时长统计、进度记忆与恢复 |
| **正文处理** | Legado 正文规则、多页正文自动续抓、`replaceRegex`、重复章节标题去除、替换净化（标题/正文作用域、限定与排除范围、正则/普通文本、测试工具、导入导出） |
| **朗读（HTTP TTS）** | 通过请求用户配置的 HTTP TTS 服务（GET/POST、URL/请求体模板 `{{speakText}}`/`{{speakSpeed}}`、请求头、内容类型校验）获取音频并由 Windows 原生 MediaPlayer 播放，不使用系统语音；句子切分、预取与缓存、暂停/继续/停止、上一句/下一句、语速 ±、定时停止（15/30/60 分钟）、自动续读下一章、当前句高亮与自动翻页/滚动跟随、朗读设置抽屉、服务管理/导入导出/测试/试听 |
| **订阅** | RSS 2.0 / Atom / JSON Feed 抓取解析、订阅源管理与刷新、未读/收藏筛选、文章阅读、收藏、打开原文（系统浏览器） |
| **设置与数据** | 浅色/深色/跟随系统主题、阅读排版实时预览、网络设置（UA / 超时 / 线程 / 代理）、**朗读设置**（HTTP TTS 服务列表/添加/编辑/删除/导入导出/测试/试听、语速/音量/预取/自动续章/高亮/跟随、朗读缓存清理）、缓存统计与清理、数据目录、ZIP 备份导出与恢复（书籍、书源、TTS 服务、替换规则、书签、订阅、设置、封面） |

> 软件不内置任何书源或内容；与 Legado 一样由用户自行导入书源（Legado 书源 JSON 格式）或本地书籍。

---

## 运行

```powershell
# 直接运行构建产物（需 .NET 9 Desktop Runtime；发布包已自带运行时）
.\dist\win-x64\LegadoPC.exe

# 指定独立数据目录（默认 %LOCALAPPDATA%\LegadoPC）
.\dist\win-x64\LegadoPC.exe --data-dir D:\MyLegadoData
```

数据目录结构：`books.json`、`sources.json`、`tts_sources.json`、`replace_rules.json`、`bookmarks.json`、`rss_*.json`、`settings.json`、`reading_sessions.json`、`cookies.json`、`chapters/`（目录与章节缓存）、`covers/`（封面/图片缓存）、`cache/tts/`（朗读音频缓存）。

### HTTP TTS 服务配置

「设置 → 朗读（HTTP TTS 服务）」→ 添加服务：

- **GET 模板**：`https://tts.example.com/speech?text={{encodeURIComponent(speakText)}}&speed={{speakSpeed}}`
- **POST JSON 模板**：地址 `https://tts.example.com/v1/audio/speech`，请求体 `{"text": {{JSON.stringify(speakText)}}, "speed": {{speakSpeed}}, "format": "mp3"}`
- `{{speakText}}` 为当前句文本，`{{speakSpeed}}` 为语速（0~10，等于 5 + 语速设置）；可直接写 `{{speakText}}`（自动 URL 编码）或使用任意 JS 表达式；请求头支持 JSON 对象（如 `{"Authorization":"Bearer ..."}`）。
- 服务需返回 MP3 / WAV / M4A / WMA 音频流；`application/json`、`text/*` 响应或空响应视为错误并提示服务端内容；可用内容类型校验正则进一步限制。
- 在服务编辑窗口可直接“测试服务”（真实请求并显示耗时、Content-Type、大小与格式），在设置页可“试听选中服务”。

## 构建与测试

要求：Windows x64；.NET 9 SDK（本机位于 `C:\Users\cheng\.dotnet9`，脚本会自动探测，也可用环境变量 `DOTNET_EXE` 指定）。

```powershell
.\scripts\build.ps1     # 构建 Core + WPF 应用 + 测试
.\scripts\test.ps1      # 运行全部自动测试（57 项，含 TTS 与离屏 UI 测试）
.\scripts\publish.ps1   # 发布自包含 win-x64 版本到 dist\win-x64 并生成 zip
```

### 测试说明（沙箱约束）

- 全部测试都在测试进程内完成：**不启动桌面程序、不创建可见窗口、不调用用户桌面、不模拟鼠标键盘、不抢占焦点**。
- UI 测试使用进程内 STA 线程上的 **离屏 WPF 可视化树**（`Measure/Arrange` + `RenderTargetBitmap`）渲染真实界面与截图，并直接调用窗口/视图的交互逻辑验证功能（见 `tests/LegadoPC.Core.Tests/HeadlessUiTests.cs`）。
- 集成测试使用测试进程内置的 `TcpListener` 迷你 HTTP 服务（`TestServer.cs`）模拟书站：搜索 / 发现 / 详情 / 分页目录 / 分页正文 / JSON POST / Cookie / 重定向 / GBK / RSS / Atom。
- 测试生成的界面截图位于 `scratch/_tmp/headless-shots/`，详细结果见 `D:\WorkSpace\docs\misc\legado-pc\TEST_REPORT.md`。

---

## 工程结构

```
legado-pc/
├─ src/
│  ├─ LegadoPC.Core/            # 平台无关核心库（net9.0）
│  │  ├─ Models/                # BookSource/Book/BookChapter/ReplaceRule/RSS/Settings...
│  │  ├─ Rule/                  # 规则引擎：AnalyzeRule、AnalyzeUrl、HtmlAnalyzer、JsonPath、
│  │  │                         #   JsEngine(Jint)、RuleAnalyzer、HtmlFormatter
│  │  ├─ Http/                  # HttpService、CookieStore
│  │  ├─ Storage/               # DataStore（JSON 持久化 + 缓存）
│  │  ├─ Services/              # WebBookService、LibraryService、LocalBookService、
│  │  │                         #   SearchService、ReplaceProcessor、BookSourceTester、RssService、BackupService
│  │  ├─ Tts/                   # HTTP TTS：HttpTtsSource、HttpTtsRequestBuilder/TtsTemplate、
│  │  │                         #   HttpTtsService（请求/校验/缓存）、TtsTextSplitter、TtsPlaybackController
│  │  └─ Utils/                 # URL/编码/文本工具
│  └─ LegadoPC.App/             # Windows WPF 应用（net9.0-windows）
│     ├─ MainWindow.xaml        # 左侧导航 + 视图容器
│     ├─ Views/                 # Bookshelf/Explore/Search/Sources/Replace/Rss/Settings + ReaderWindow + 各类对话框
│     └─ Services/              # ThemeManager、MediaPlayerAudioPlayback、ImageLoader、AppServices
├─ tests/LegadoPC.Core.Tests/   # xUnit：规则引擎 / 服务集成 / 离屏 UI 测试
├─ reference/legado-android/    # 上游 Android 源码快照（只读对照，GPL-3.0）
├─ scripts/                     # build / test / publish 脚本
├─ dist/                        # 发布产物（发布脚本生成）
└─ scratch/                     # 临时文件（不随发布）
```

## Legado 兼容性

- 书源 JSON 字段与 Legado 一致（`bookSourceUrl`、`searchUrl`、`exploreUrl`、`ruleSearch/Explore/BookInfo/Toc/Content`、`ruleSearch` 等字段可为对象或 JSON 字符串）。
- 规则语法兼容：`&&`、`||`、`%%`、`@CSS:`、`@XPath:` / `/`、`@Json:` / `$.` / `$[`、`@js:` / `<js>`、`{{JS}}`、`$1` 捕获、`@put` / `@get`、`##正则##替换`、传统 `class./tag./id.` 索引写法（`.0`、`.-1`、`!0`、`[0,2]`、`[0:2]`、`[-1:0]`）、`@text/@textNodes/@ownText/@html/@all/@属性/abs:`。
- URL 规则：`{{key}}`、`{{page}}`、`<1,2,3>` 分页、`@js:`、`<js>`、`,{JSON}` 请求选项（`method/headers/body/charset/retry/js/type/webJs` 等）、表单/JSON/XML 请求体与编码。
- JavaScript 绑定：`result/src/baseUrl/book/chapter/source/key/page/title`、`java.ajax/ajaxAll/get/put/base64*/md5*/timeFormat/htmlFormat/encodeURI/log`、`cookie.*`、`cache.*`、`source.jsLib`。
- 未实现范围（与核心阅读无关的 Android 专属或扩展能力）：书源登录 UI（`loginUi`）、WebView 渲染（`webView:true` 走普通 HTTP）、音频/图片/文件型书源播放或下载、自定义 RSS 规则（仅标准 RSS/Atom/JSON Feed）、本地 PDF/MOBI/UMD/AZW3、WebDAV 云同步、在线书源仓库。详见 `D:\WorkSpace\docs\misc\legado-pc\COMPATIBILITY.md`。

## 许可

GPL-3.0。界面图标使用 Windows 自带 Segoe MDL2 Assets 字体；应用图标为自制。规则引擎与设计思路来自 Legado 开源项目，感谢 Legado 作者与社区。
