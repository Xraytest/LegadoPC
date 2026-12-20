# 开源阅读 · Legado PC

> 把 [Legado / 开源阅读](https://github.com/CCSSNE/legado)（Android 小说阅读器）的核心能力，以 **原生 Windows 桌面软件** 的形式重新实现。

**C# · .NET 9 · WPF** ｜ **Windows 10 / 11 x64** ｜ **不含 Electron / WebView / 浏览器内核** ｜ **GPL-3.0**

**GitHub**：<https://github.com/Xraytest/LegadoPC>

[项目文档](docs/README.md) · [架构说明](docs/ARCHITECTURE.md) · [兼容性说明](docs/COMPATIBILITY.md) · [测试报告](docs/TEST_REPORT.md) · [交付状态](docs/STATUS.md) · [实时同步机制](docs/SYNC.md)

---

## 界面预览

| 书架（浅色） | 搜索（多源合并） |
| --- | --- |
| ![书架](docs/screenshots/v01_bookshelf_light.png) | ![搜索](docs/screenshots/v03_search_light.png) |

| 阅读器（纸墨） | 朗读（HTTP TTS 控制条 + 句高亮） |
| --- | --- |
| ![阅读器](docs/screenshots/r01_reader_paper.png) | ![朗读](docs/screenshots/t01_reader_tts_playing.png) |

| 设置 · HTTP TTS 服务 | 书源编辑与测试 |
| --- | --- |
| ![设置-朗读](docs/screenshots/t10_settings_tts.png) | ![书源编辑](docs/screenshots/d01_source_editor.png) |

> 更多截图见 [docs/screenshots](docs/screenshots)（43 张，均为真实界面离屏渲染，含 v1.3.0 同步设置与阅读器实时同步）。

---

## 这是什么

Legado PC 是一个面向 Windows 的原生小说阅读器：

- **书源驱动**：兼容 Legado 书源 JSON 与规则语法，由用户导入自己的书源；搜索、发现、详情、目录、正文全部由规则引擎解析。
- **本地阅读**：支持导入 TXT 与 EPUB，配合排版、主题、目录、书签、进度恢复、阅读时长统计。
- **朗读（HTTP TTS）**：按句请求用户配置的在线 TTS 服务获取音频并原生播放，**不调用系统语音合成**。
- **纯原生实现**：界面全部为 WPF 原生控件与 FlowDocument；规则/模板中的 JavaScript 由纯 .NET 的 Jint 解释器执行，与浏览器无关。
- **不内置任何书源、TTS 服务或内容**（与 Legado 一致，内容来源由用户自行配置）。

### v1.3.0 更新

- **手机版 ↔ PC 版阅读进度实时同步**：通过部署于 ali01 `https://47.114.118.194:18500` 的 legado-sync 同步服务（HTTPS + 证书指纹钉扎 + 同步密钥；服务端源码与部署脚本不随公开仓库分发）与 PC 端 `ProgressSyncService`（启动全量合并 → 去抖 600ms 上传 → `/events` 长轮询秒级接收）。本机翻页/换章后另一端通常 1 秒内自动跳到同一章同一位置并提示来源设备；同一本书按「书名+作者」匹配，冲突按较新阅读时间胜出，不通读/不回推/断网自动追平。
- 设置页新增「阅读进度实时同步」卡片：启用开关、服务器地址、同步密钥（仅存本机）、设备名称、证书指纹、保存并应用 / 测试连接 / 立即同步、实时状态与已登记设备。
- **手机版（Android）重构**（`reference/`）：新增 `io.legado.app.help.sync` 包（OkHttp 指纹钉扎客户端 + 长轮询同步管理器）、`ReadBook` 进度上报与远端实时跳转/位置换算、设置页同步分区，并已构建 APK。
- 新增 10 项 PC 测试（端到端同步 8 + 离屏 UI 2），全量 **68 / 68**（PC）通过（本地完整验证另含部署环境的 13 项同步服务端单元测试）。详见 [docs/SYNC.md](docs/SYNC.md)。

### v1.2.1 更新

- 阅读菜单重做样式并补齐 TTS 控制区：分区布局（常用操作 4×2、章节、朗读（HTTP TTS 服务）+ 底部操作提示）、无空格子与冗余说明；朗读区内置实时状态（正在朗读/已暂停/缓冲中/朗读完成/未在朗读 + 句进度 + 服务名）、服务选择、开始/暂停/继续、上一句、下一句、停止、定时（关/15/30/60 分）、语速 −/+（显示 speakSpeed）；操作时菜单保持打开，与底部朗读条、高亮、设置实时联动。

### v1.2.0 更新

- 修正阅读页面点击切页与菜单缺失：单击正文左侧/右侧可靠翻页（滚动模式翻一屏）；单击中部、右键或顶栏 `⋯` 按钮打开**阅读菜单**（目录、书签列表、添加/移除书签、朗读、阅读设置、切换主题、全屏、缓存后续、上一章/下一章、返回书架），点击空白/Esc/再次单击关闭；支持快捷键 `M`。
- 通过事件命中（不透明覆盖层）实现点击切页，不再遮挡错误面板与滚动条，可正常拖动选择文字/滚动。
- 新增 1 项离屏 UI 测试，全量 **58 / 58** 通过。

### v1.1.0 更新

- 朗读完整重做为 **HTTP TTS 服务**：服务管理/测试/试听、逐句请求与预取缓存、朗读控制条、当前句高亮与自动翻页/滚动跟随、语速/音量/定时、自动续章；移除 `System.Speech` 系统语音。
- 新增 15 项 TTS 自动测试，全量 57 / 57 通过。

---

## 功能特性

### 书架与本地书籍

- 网格 / 列表视图、封面缓存、继续阅读横幅、置顶、自定义分组标签、分组/关键字筛选、多种排序。
- 拖拽文件或文件夹导入；移除书架不删除本地文件。
- **TXT**：UTF-8 / UTF-16 / GBK / GB18030 自动识别，章节自动切分（前言、无标题长文自动分节）。
- **EPUB**：OPF 元数据、NCX / EPUB3 Nav 目录、封面、正文与图片提取。

### 书源与搜索

- 完整 Legado 书源 JSON（规则字段可为对象或 JSON 字符串）：启用/停用、分组、搜索。
- 书源编辑器：JSON 格式化 / 还原 / 复制；**书源测试**依次校验搜索、发现、详情、目录、正文并显示耗时与结果；规则速查说明。
- 文件 / 剪贴板 / 网址导入，导出；**内置兼容**：`@CSS:`、`@XPath:` / `/`、`@Json:` / JSONPath、`@js:` / `<js>` / `{{JS}}`、`@put/@get`、`$n`、`##正则##替换`、传统选择器与索引、URL 模板/分页/`,{JSON}` 请求选项等。
- 多书源并发搜索、同名结果合并与来源切换、精确/包含匹配排序、搜索历史、取消搜索。
- 发现页按书源分类浏览、翻页、详情预览与加入书架。
- 详情页：更新详情与目录、缓存全部章节、切换书源（候选搜索与失败回滚）、书架分组。

### 阅读器

- 仿真翻页 / 上下滚动双模式，FlowDocument 中文排版（缩进、两端对齐、行高、段距、字号、字体、版心宽度、加粗）。
- 5 套阅读主题（纸墨 / 素白 / 护眼 / 羊皮 / 夜间）+ 自定义背景/文字颜色。
- 目录抽屉（章节搜索、缓存标记）、设置抽屉、进度滑块与页码/百分比、自动缓存后续章节。
- 书签（添加/移除/列表跳转/删除）、简繁转换（Windows 原生 NLS）、全屏（F11）、进度记忆与恢复、阅读时长统计。
- **点击切页与阅读菜单**：单击正文左/右侧上一页/下一页（滚动模式上下翻一屏）；单击中部、右键正文或顶栏 `⋯` 按钮打开阅读菜单——常用操作（目录、书签列表、添加/移除书签、阅读设置、切换主题、全屏、缓存后续、返回书架）、章节（上一章/下一章）、朗读（HTTP TTS）控制区（服务选择、开始/暂停/继续、上一句、下一句、停止、定时、语速 −/+、实时状态）；点击空白、Esc 或再次单击关闭。

### 朗读（HTTP TTS 服务，不使用系统语音）

- 在「设置 → 朗读（HTTP TTS 服务）」管理服务：添加 / 编辑 / 删除 / 启用 / 设为当前 / 导入导出；服务编辑窗口支持一键填入 GET / POST JSON 示例模板、**测试服务**（真实请求并显示耗时、Content-Type、大小、格式）。
- 模板变量：`{{speakText}}`（当前句）、`{{speakSpeed}}`（0~10，= 5 + 语速）及任意 JS 表达式（如 `{{encodeURIComponent(speakText)}}`、`{{JSON.stringify(speakText)}}`）。
- 支持 GET / POST、请求头 JSON、JSON / 表单 / 文本请求体、超时、内容类型校验正则；`application/json`、`text/*` 或空响应视为错误并展示服务端消息。
- 播放格式：**MP3 / WAV / M4A / WMA**（Windows Media Foundation 原生播放）。
- 朗读控制条：状态（服务名与句进度 / 缓冲 / 暂停）、上一句、暂停/继续、下一句、下一章、停止、语速 −/+、定时停止（关 / 15 / 30 / 60 分钟）。
- 当前朗读句高亮并自动翻页/滚动跟随；读完自动续读下一章；全书读完提示；手动切换章节保持朗读。
- 逐句预取 + 磁盘缓存（上限 256MB，可清理）、请求失败重试、单句失败跳过并提示、连续 5 次失败停止。

### 阅读进度实时同步（手机版 ↔ PC 版 · legado-sync on ali01）

- 阅读进度（章节索引、章内千分比位置、章节名、进度时间）通过 HTTPS 同步服务实时互通；PC 原生后台 `HttpClient` 长轮询，不引入任何 Web 技术。
- 设置 →「阅读进度实时同步」：填写同步密钥后即自动连接；手机版在「备份与恢复」设置页同一位置配置相同服务器/密钥即可。
- 详细机制、协议与手机版说明见 [docs/SYNC.md](docs/SYNC.md)。

### 替换净化、订阅与设置

- **替换净化**：标题/正文作用域、正则/普通文本、限定与排除范围、测试工具、导入导出；非法正则不影响其他规则。
- **订阅**：RSS 2.0 / Atom / JSON Feed，三栏阅读、未读/收藏筛选、收藏、打开原文。
- **设置**：浅色 / 深色 / 跟随系统、排版实时预览、网络设置（User-Agent / 超时 / 搜索线程 / HTTP 代理）、朗读设置（服务、语速、音量、预取、自动续章、高亮、跟随）、缓存统计与清理、ZIP 备份导出与恢复（书籍、书源、TTS 服务、替换规则、书签、订阅、设置、封面）。

---

## 下载与运行

1. 解压 `dist/LegadoPC-1.3.0-win-x64.zip`（或使用 `dist/win-x64/` 目录；桌面已创建快捷方式「开源阅读 Legado PC」）。实时同步需要在设置页填写同步密钥（部署时生成，仅保存在本机设置中，不随仓库分发）。
2. 运行 `LegadoPC.exe`。发布包为**自包含**（已含 .NET 9 运行时），无需安装 .NET 或 Android 环境。
3. 默认数据目录：`%LOCALAPPDATA%\LegadoPC`；可指定独立目录：

```powershell
.\LegadoPC.exe --data-dir D:\MyLegadoData
```

数据目录包含：`books.json`、`sources.json`、`tts_sources.json`、`replace_rules.json`、`bookmarks.json`、`rss_sources.json`、`rss_articles.json`、`settings.json`、`reading_sessions.json`、`cookies.json`、`chapters/`、`covers/`、`cache/tts/`。

---

## 快速上手

### 1. 导入书源

「书源」页 → 文件导入 / 剪贴板导入（复制 Legado 书源 JSON）/ 网址导入 / 新建书源。保存后可在编辑窗口点击「开始测试」验证搜索→发现→详情→目录→正文是否可用。

### 2. 搜索与阅读

「搜索」输入书名或作者 → 结果按来源合并显示 → 加入书架 → 点击「查看详情」可预览并开始阅读；「发现」页可按书源分类浏览。

### 3. 配置 HTTP TTS 服务

「设置 → 朗读（HTTP TTS 服务）」→「添加服务」：

- **GET 示例**：地址 `https://tts.example.com/speech?text={{encodeURIComponent(speakText)}}&speed={{speakSpeed}}`
- **POST JSON 示例**：地址 `https://tts.example.com/v1/audio/speech`，请求体
  `{"text": {{JSON.stringify(speakText)}}, "speed": {{speakSpeed}}, "format": "mp3"}`
- 需要鉴权时填写请求头 JSON，如 `{"Authorization":"Bearer xxx"}`；点击「测试服务」验证返回的是受支持的音频流。
- 阅读时点击顶部朗读按钮或按 `T` 开始朗读。

### 4. 阅读操作

- 翻页：`←/→`、`PageUp/PageDown`、空格、鼠标滚轮，或**单击正文左侧/右侧**；滚动模式下单击左/右侧上下翻一屏。
- 阅读菜单：**单击正文中部**、**右键正文**、顶栏 `⋯` 按钮或按 `M`；包含目录/书签、阅读设置、切换主题、全屏、缓存后续、上下章、返回书架，以及朗读（HTTP TTS）控制区（服务、开始/暂停/继续、上一句、下一句、停止、定时、语速 −/+、实时状态）。点击菜单外空白、`Esc` 或再次单击中部关闭。

### 阅读快捷键

| 按键 | 功能 |
| --- | --- |
| `←` / `PageUp` | 上一页 |
| `→` / `PageDown` / `空格` | 下一页（`Shift+空格` 上一页） |
| `↑` / `↓` | 翻页模式：上一章 / 下一章；滚动模式：上下滚动 |
| `Home` / `End` | 章首 / 章末 |
| `[` / `]` | 上一章 / 下一章 |
| `+` / `-` | 放大 / 缩小字号 |
| `B` | 添加 / 移除本章书签 |
| `T` | 开始 / 暂停朗读 |
| `M` | 打开 / 关闭阅读菜单（也可单击正文中部或右键正文） |
| `F11` | 切换全屏 |
| `Esc` | 关闭面板 / 退出全屏 / 返回书架 |

---

## Legado 兼容性

- 书源字段与规则语法见 [COMPATIBILITY.md](docs/COMPATIBILITY.md)：书源 JSON、规则切分 `&&/||/%%`、HTML/CSS/XPath/JSONPath/JS/正则、URL 模板与请求选项、Cookie、编码、替换规则、RSS、HTTP TTS 等均已对齐或扩展。
- **不在范围**（已在文档明确声明）：书源登录 UI / WebView 渲染、音频/图片/文件型书源、自定义 RSS 规则、本地 PDF/MOBI/UMD/AZW3、云同步、在线书源仓库。
- **TTS 仅支持 HTTP 服务**：不调用系统语音合成；不兼容 Legado 的 `loginUi/loginCheckJs` 及音频书源播放。

---

## 构建与测试

环境：Windows x64、.NET 9 SDK（脚本自动探测 `C:\Users\cheng\.dotnet9`，可用环境变量 `DOTNET_EXE` 指定）。

```powershell
.\scripts\build.ps1     # 构建 Core、WPF 应用与测试
.\scripts\test.ps1      # 运行全部 68 项 PC 自动测试（本地有同步服务端脚本时附带 13 项服务端测试）
.\scripts\publish.ps1   # 发布自包含 win-x64 到 dist\win-x64 并生成 zip
```

### 测试说明（沙箱约束）

- **68 项** PC 自动测试：规则引擎 18、服务集成 20、HTTP TTS 单元 13、实时同步端到端 8、离屏 UI 5、离屏 TTS UI 2、离屏同步 UI 2。同步端到端与离屏同步 UI 共 10 项会在 127.0.0.1 随机端口启动本地 legado-sync 服务进程（需本地部署端脚本，该脚本不随公开仓库分发；缺失时这 10 项自动 Skip），不访问外网。本地完整验证另含部署环境的 13 项同步服务端 Python 单元测试。
- 全部在测试进程内完成：**不启动桌面程序、不创建可见窗口、不调用用户桌面、不模拟键鼠、不抢占焦点**。
- UI 测试在 STA 线程以离屏 WPF 可视化树 + `RenderTargetBitmap` 渲染截图并驱动交互逻辑；集成测试仅访问进程内 `127.0.0.1` 测试服务器。
- 真实音频发声由 WPF `MediaPlayer` 负责，沙箱内以注入的假音频后端验证控制逻辑，未实际出声测试；真实 TTS 服务需用户自行配置。

---

## 项目结构

```
legado-pc/
├─ src/
│  ├─ LegadoPC.Core/           # net9.0 核心库：规则引擎/Rule、HTTP、TTS、存储、服务
│  └─ LegadoPC.App/            # net9.0-windows WPF 应用：视图、对话框、主题、MediaPlayer 后端
├─ tests/LegadoPC.Core.Tests/  # xUnit：规则/集成/TTS/实时同步/离屏 UI 测试
├─ reference/                  # 手机版（Android）源码：上游 CCSSNE/legado 快照 + help/sync 同步重构（GPL-3.0）
├─ scripts/                    # build / test / publish 脚本
├─ dist/                       # 发布产物（发布脚本生成，不入库）
├─ scratch/                    # 临时文件（不入库）
└─ README.md · LICENSE
```

同步服务端源码、部署脚本与服务端测试仅保存在部署环境，不随本公开仓库分发。

详细设计见 [ARCHITECTURE.md](docs/ARCHITECTURE.md)。

---

## 常见问题

**为什么软件里没有书？**
Legado PC 与 Legado 一样不提供书源和内容。请导入你自己的 Legado 书源 JSON，或导入本地 TXT/EPUB。

**朗读没有声音？**
朗读必须先在「设置 → 朗读（HTTP TTS 服务）」配置返回音频流的 TTS 服务。点击「测试服务」/「试听选中服务」检查响应是否为 MP3/WAV 等音频；返回 JSON 或纯文本会显示为错误。

**TTS 服务返回什么格式？**
MP3、WAV、M4A(AAC)、WMA；OGG/FLAC 会提示不受支持。

**支持哪些本地格式？**
TXT 与 EPUB。PDF / MOBI / UMD / AZW3 不在当前范围。

**数据会上传到任何地方吗？**
除你访问的书源、TTS 服务与订阅地址外不上传任何数据；全部书籍、设置、缓存与 Cookie 均保存在本地数据目录。

**如何迁移或备份？**
「设置 → 数据与备份」导出 ZIP 备份并恢复；不包含本地书籍原文件与章节缓存。

---

## 许可与致谢

- 本项目遵循 **GNU GPL v3**（与上游 Legado 一致，见 [LICENSE](LICENSE)）。
- 规则语义与设计参考 [Legado / 开源阅读](https://github.com/CCSSNE/legado)；上游源码快照仅作只读对照保存在 `reference/legado-android/`。
- 界面图标使用 Windows 自带 `Segoe MDL2 Assets` 字体；应用图标为自制。
