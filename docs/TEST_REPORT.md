# 测试报告

- 日期：2026-12-19
- 环境：Windows 11 Pro for Workstations 10.0.26200 (x64)，.NET SDK 9.0.321（`C:\Users\cheng\.dotnet9`），xUnit 2.9.2，Jint 4.18.2，HtmlAgilityPack 1.13.1 + Fizzler 1.2.1，Newtonsoft.Json 13.0.4
- 命令：`powershell -ExecutionPolicy Bypass -File scripts\test.ps1`（即 `dotnet test tests\LegadoPC.Core.Tests\LegadoPC.Core.Tests.csproj`）
- 结果：**68 / 68 通过，0 失败，总耗时约 90 秒**；本地完整验证另含部署环境的同步服务端 Python 单元测试 **13 / 13 通过**（约 2.5 秒；服务端测试脚本不随公开仓库分发）。v1.3.0 新增 `SyncTests`（8 项，真实启动本地 legado-sync 服务进程的端到端同步）与 `HeadlessSyncUiTests`（2 项，设置页同步区 + 阅读器实时同步离屏 UI）；v1.2.1：58 项；v1.2.0：57 项；v1.1.0：56 项

## 1. 沙箱与桌面隔离（强制约束）

用户明确要求「沙箱测试严禁直接调用用户桌面」「严禁抢占用户焦点」。测试实现严格遵守：

1. **不启动任何可见程序**：测试不 `Process.Start` 应用、不使用 UI 自动化驱动桌面。
2. **不创建窗口 / HWND**：离屏 UI 测试在测试进程内的 STA 线程中构造 WPF `Application` 资源与 `Window`/`UserControl` 对象，但**从不调用 `Show()` / `ShowDialog()` / `DragMove()` / `Focus()`**；不使用 FlaUI/UIA/输入模拟，不发送键鼠事件。
3. **离屏渲染**：对控件执行 `Measure/Arrange/UpdateLayout` 后使用 `RenderTargetBitmap` 生成 PNG（`tests/LegadoPC.Core.Tests/HeadlessUi.cs`），不调用 `CopyFromScreen` 等桌面截屏 API。
4. **网络隔离**：集成测试与 UI 测试只访问测试进程内 `TcpListener` 启在 `127.0.0.1` 随机端口的迷你 HTTP 服务（`TestServer.cs`），不依赖外网、不访问局域网设备。
5. **测试数据隔离**：每个用例使用 `%TEMP%\legadopc-*` 下的独立临时数据目录，不读写用户 `%LOCALAPPDATA%\LegadoPC` 数据。

> 说明：开发早期曾尝试桌面 UI 自动化，该方式已被彻底移除（FlaUI 依赖与相关测试文件均已删除），当前仓库不存在任何触碰用户桌面的测试代码。

## 2. 测试组成

### 2.1 规则引擎测试 — `RuleEngineTests.cs`（18 项）

| 用例 | 覆盖点 |
| --- | --- |
| SplitRule_RespectsBracketsAndQuotes | `&&/||/%%` 平衡切分，方括号/引号内不误切 |
| Html_CssAndLegacySelectors | 传统 `class./tag./` 索引、CSS 选择器、`:nth-child`、`@CSS:` + `@text/@属性` |
| Html_IndexSyntaxAndTextModes | `[0,2]`、`!0`、`[0:1]`、`[-1:0]`、`[2:0:-1]`；`text/textNodes/html/all/ownText`、`abs:` |
| Html_CombinationOperators | `&&`、`||`、`%%` |
| Html_RegexReplacementRules | `##match##replacement` 与 `###` 仅首匹配 |
| Html_XPath | `text()`、`@attr`、`@XPath:`、元素上下文相对路径 |
| Html_RegexElementExtraction | `:` 正则模式元素/分组提取 |
| JsonPath_BasicsAndFilters | 属性/下标/负下标/通配/`..`/区间/联合/过滤（比较、存在、字符串）/`@Json:`/顶层数组 |
| JsonPath_ElementsAndNestedRules | JSON 元素列表 + 子规则；HTML `<script type="application/json">` 内嵌 JSON |
| JavaScript_TemplatesAndHelpers | `{{}}`、`@js:`、规则拼接 JS、`java.base64/md5`、`source` 绑定 |
| JavaScript_JsonObjectResultPropertyAccess | `<js>` 对象链式访问、JSONPath→JS |
| PutGetVariables | `@put/@get`、跨调用、JS `java.get/put` |
| JsonPath_InnerRuleReplacement | `{$jsonpath}` 内嵌替换 |
| AnalyzeUrl_KeyPageAndEncoding | `{{key}}`/`{{page}}`/`<1,2,3>`/`encodeURIComponent`/`@js:`/相对地址/查询编码 |
| AnalyzeUrl_OptionsPostHeadersBody | `,{...}` 选项：POST 表单/JSON、headers、charset、retry、`js` 改写 URL、`<js>` + `@result` |
| HtmlFormatter_CleansContent | 标签清理、`&nbsp;`、脚本/样式内容移除、保留并绝对化图片 |
| Utils_UrlAndText | 相对地址、书名/作者格式化、GBK 检测与回退 |
| ChineseConverter_Works | 汉/漢双向转换 |

### 2.2 服务与集成测试 — `ServiceTests.cs`（20 项）

| 用例 | 覆盖点 |
| --- | --- |
| Search_CssSource_ParsesAllFields | GET 搜索全字段（名称/作者/分类/简介/封面/详情地址/最新章节/字数/来源） |
| Search_Page2_AndKeywordVariants | 搜索分页、关键词变化结果 |
| Search_JsonPostSource_UsesPostFormAndJsonRules | POST 表单请求体/编码、JSONPath 规则、`@js` 拼接详情地址 |
| Explore_KindsAndPagination | `名称::地址` 分类解析、发现第 1/2 页与 `{{page}}` |
| Explore_JsonKindsFormat | JSON 数组分类解析 |
| BookInfo_TocPagination_And_ContentPagination | 详情解析、两页目录续抓（5 章顺序/索引/绝对地址）、正文两页续抓、`replaceRegex` 去广告 |
| Search_AddToShelf_ReadWithCache_AndRefresh | 加入书架→目录→净化阅读→章节缓存命中不再请求→进度保存→离线批量缓存 |
| SearchService_MergesAndDedupesSources | 多源并发合并、同名同作者来源聚合、排序、进度回调 |
| Http_Cookie_Redirect_Gbk | Set-Cookie 与二次请求、Cookie 持久化重载、JS `getCookie`、302 重定向、GBK 响应解码与规则解析 |
| SourceTester_AllStepsPass | 书源测试 5 步全部通过 |
| ReplaceRules_ApplyToContentAndTitle | 标题/正文作用域、限定范围、非法正则容错、非正则替换、关闭净化 |
| ReplaceProcessor_ScopeMatching | 书名/正则范围、excludeScope、顺序与输出 |
| ReadContentFormatter_ChineseConvertAndTitleDedupe | 简繁转换（含标题）、重复标题去除、空行折叠 |
| Txt_Import_ParseChapters_And_Read | UTF-8 TXT 前言+3 章、内容切片、重复导入不重复、移除不删原文件 |
| Txt_GbkEncoding_NoHeadingSplit_AndRefresh | GBK 编码 TXT、无标题长文分节、文件变更后刷新目录 |
| Epub_Import_ChaptersImagesAndCover | EPUB3 Nav 目录、元数据、封面、正文正文提取、图片落盘校验 |
| Epub_NcxToc_Import | EPUB2 NCX 目录路径 |
| Rss_FetchRssAndAtom_Dedupes | RSS 2.0 / Atom 抓取解析、二次抓取去重、无效地址报错 |
| Backup_ExportImport_Roundtrip | 书籍/书源/规则/书签/订阅/设置/变量/封面导出与导入校验、非法 ZIP 拒绝 |
| SourcesJson_ParsesLegadoFormats | 规则为字符串或对象的 Legado JSON、单对象/数组/`bookSources` 包装、错误条目、导出再解析 |

### 2.2b HTTP TTS 朗读 — `TtsTests.cs`（13 项）

> 按用户要求（INP-2211 / REQ-236）：TTS 仅通过 HTTP 请求 Web TTS 服务实现，不调用系统语音；测试服务器提供 `/tts/get`（WAV）、`/tts/post`（JSON→WAV/MP3）、`/tts/form`、错误 JSON/文本、类型不匹配、OGG、空音频、500、延迟等端点。

| 用例 | 覆盖点 |
| --- | --- |
| TtsTextSplitter_SplitsSentencesWithExactOffsets | 中文多标点/引号归属、空白与纯标点段跳过、英文句点与小数（3.14 不误切）、超长句按 120 字限长切分且偏移连续可还原 |
| TtsTextSplitter_BuildChapter_MultiParagraph | 多段落队列、段落索引、章节标题、段落计数 |
| HttpTtsTemplate_ExpandsUrlBodyHeadersAndEncodes | `{{speakText}}` 自动 UTF-8 URL 编码、`encodeURIComponent` 不二次编码、`{{speakSpeed}}`、请求头模板、POST JSON `JSON.stringify` 转义（引号/换行/反斜杠）、表单 body、非 http 拒绝、非法 JS 容错 |
| HttpTtsService_GetRequest_DecodesAudioCachesAndProbes | GET 请求参数/请求头、WAV 识别与落盘、缓存命中不重复请求、语速不同键不同、`ProbeAsync` 真实请求并返回耗时/类型/大小/格式、清理缓存 |
| HttpTtsService_PostJsonForm_AndHeaderTemplate | POST JSON body 与 Content-Type、服务端解析校验、MP3 魔数识别、POST 表单编码 |
| HttpTtsService_Errors_Retries_And_formatChecks | JSON/text 错误响应转述、内容类型正则校验、OGG 不支持提示、空音频、HTTP 500 重试次数与 `onRetry` 回调、`ProbeAsync` 失败返回、网络不可达可重试标记 |
| HttpTtsSourcesJson_ImportLegadoAndRoundtrip | Legado `HttpTTS` JSON（对象/`httpTTS` 包装）、字段默认值、缺 url 报错、导出再解析 |
| Controller_PlaysQueue_PauseResume_PrevNext_SpeedVolume | 句子顺序播放、预取下一句复用（不重复请求）、暂停/继续幂等、音量实时调整、上一句/下一句、语速变更后按新 speakSpeed 重新请求、Completed 状态 |
| Controller_Retry_SkipOnFailure_AndFatalAfterFive | 可重试错误重试成功、不可重试错误不重试并跳过（带提示）、连续 5 句失败进入 Error |
| Controller_AudioPlaybackFailure_SkipsAndContinues | 音频播放失败（MediaFailed 语义）提示并跳到下一句继续 |
| Controller_AutoNextChapterAndStop | 章节末尾调用 loader 自动续章（多次加载、结束后 Completed）、关闭自动续章不调用 loader、Stop 立即取消且不播下一句 |
| Controller_SleepTimer_StopsPlayback | 定时到点停止并提示、完成后定时被取消不误触发 |
| Controller_PauseWhileBuffering_ThenResume | 请求尚未返回时暂停 → 音频就绪立即暂停 → 继续播放完成 |

### 2.3 离屏 UI 测试 — `HeadlessUiTests.cs`（5 项，约 55 秒）

| 用例 | 覆盖与断言 |
| --- | --- |
| EmptyStates_RenderHeadless | 空数据初始化后各页渲染：书架（浅/深）、书源、发现（断言“没有可用于发现的书源”状态）、搜索、订阅、替换净化；生成 7 张截图 |
| MainViews_RenderHeadless_LightAndDark | 主窗口导航到全部 7 个视图并离屏渲染（浅色 + 深色）；发现自动加载分类与结果；搜索“星河”真实执行并断言：结果 ≥2、首条为“星河彼岸”、同名结果合并 ≥2 个来源候选；书源页导入新书源后 Store 数量 +1；订阅首篇文章渲染包含正文；设置页切换深色主题断言 `ThemeManager.IsDark` 与持久化设置；生成 10 张截图 |
| Reader_Headless_Pagination_Drawers_Themes_Scroll_Bookmark_Resume | 本地长文 3 章离屏阅读：首章多页分页、下一页页码/进度前进、下一章加载（第 2/3 章）、目录抽屉、设置抽屉、护眼/夜间主题调色板渲染、滚动模式切换（进度文本“本章”）、字号 20→26 重新分页页数不减、书签添加/移除/再添加、翻页后模拟关闭保存进度（章节、标题、千分比）、重新打开恢复到第 2 章与同一进度（±80‰）；生成 10 张截图 |
| Reader_ClickZones_AndMenu_Headless | 阅读页点击/菜单：右侧单击（0.9）→ 下一页（第 2/N 页）、左侧（0.1）→ 上一页；中部（0.5）→ 打开阅读菜单并断言副标题（书名/章节/「第 1/2 章」）、动态“添加书签/开始朗读”；菜单“切换主题”纸墨→素白且菜单关闭、Toast 提示；菜单“目录”→ 打开目录抽屉，抽屉打开时点击正文仅收起抽屉不翻页不弹菜单；菜单添加书签→书签落库→再开菜单文案变“移除书签”→移除清空；菜单“阅读设置”→ 打开设置抽屉；菜单“开始朗读”无服务时 Toast 提示且菜单保持打开；断言朗读区初始状态（未在朗读、定时：关、语速 0（5）、服务下拉框、上/下一句与停止禁用）；右键开/关菜单、顶栏菜单按钮开/关、菜单“下一章”加载第二章；滚动模式下右侧/左侧点击上下翻一屏（断言滚动偏移变化）、中部点击打开菜单；生成 4 张菜单截图（m01–m04） |
| Dialogs_Headless_RenderAndLogic | 新建书源编辑窗口：写入 Legado JSON → 运行书源测试（断言“全部通过 5/5”）→ 渲染 → 保存入库；替换规则编辑窗口：字段填写 → 测试替换（断言输出）→ 渲染 → 保存；本地与网络书籍详情窗口加载目录、缓存全部章节（断言“缓存完成”与缓存文件存在）并渲染；书签窗口、规则说明、文本输入对话框渲染；换源窗口：搜索候选（断言候选数 ≥1）→ 渲染 → 切换书源（断言 `Switched` 且 Store 中来源已变更）；生成 8 张截图 |

### 2.3b 离屏 TTS UI 测试 — `HeadlessTtsUiTests.cs`（2 项，约 15 秒）

| 用例 | 覆盖与断言 |
| --- | --- |
| Tts_Reader_Headless_FullLifecycle_AndSettingsManagement | 注入假音频后端、真实请求测试服务器 `/tts/get`：开始朗读（TTS 条显示状态/服务名/句进度，首句高亮文本精确匹配，请求 speed=5 首句并预取后两句）；暂停/继续（状态文案“已暂停”、Pause/Resume 调用）；下一句/上一句（进度与高亮切换）；语速 +1 后下一句以 speed=6 重新请求；定时循环 关/15/30/60/关；停止（隐藏朗读条、清除高亮、Idle）；自动续读第二章（加载新章节后继续播放且高亮新章首句，请求第二章文本）；夜间主题重绘后朗读与高亮保持；最后一句播完 → Completed、隐藏朗读条、清除高亮、Toast“全书朗读完毕”。菜单 TTS 控制区：朗读中打开菜单断言状态“正在朗读 · 第 1/2 句 · 测试TTS服务”、按钮“暂停”、上/下一句与停止可用、服务下拉、语速显示“语速 +1（6）”、定时“关”；菜单暂停→“已暂停/继续”，继续→“正在朗读/暂停”；菜单下一句/上一句→句索引、进度文案与高亮句联动；菜单语速 −/+ 回到 0/+1；菜单定时 15→30→60→关；关闭菜单后朗读继续；全书完成后菜单状态“朗读完成/开始朗读”，菜单内重新开始朗读再停止→“未在朗读”；设置页：服务列表渲染、“当前”标记、添加服务窗口测试成功（WAV/耗时/大小）并保存、重新选择当前服务、试听请求并播放、试听完成、朗读缓存统计；生成 7 张截图（t01/t02/t03/t04/t05/t06/t10/t11） |
| Tts_Reader_NoService_ShowsHint | 未配置任何 TTS 服务时点击朗读：不崩溃、不弹朗读条、Toast 提示“尚未配置 HTTP TTS 服务”，状态保持 Idle |

### 2.5 阅读进度实时同步测试 — `SyncTests.cs`（8 项）与 `HeadlessSyncUiTests.cs`（2 项，约 20 秒）

每个用例在 127.0.0.1 随机端口启动本地 legado-sync 服务进程（临时数据目录），不访问外网；服务端脚本不随公开仓库分发，本地缺失时这 10 项在测试结果中标记为 Skip。

| 用例 | 覆盖与断言 |
| --- | --- |
| KeyNormalization_MatchesServer | PC 端 `ComputeBookKey/NormalizeText` 与服务端键一致的跨语言校验（全半角空白、大小写）、指纹归一化 |
| Client_Auth_Errors_And_TestConnection | 错误密钥 401 错误消息“同步密钥无效”、非法 URL 报配置错误、`TestConnectionAsync` 成功文本含 legado-sync |
| Client_PushPull_LongPoll_Realtime | 推送→拉取→长轮询立即返回；长轮询挂起后被新推送 <4s 唤醒并带回新记录；旧 `chapterTime` 推送被拒绝并返回权威记录 |
| TwoDevices_RealtimeSync_BothDirections_AndPersisted | 两个 `ProgressSyncService`（PC / 模拟手机）连同一服务：PC 上报 → 手机端秒级收到并更新本地书与 books.json；手机上报 → PC 端秒级收到；设备列表含两台设备与“已连接”状态 |
| OfflineDevice_CatchesUpOnStart_NewerWins | 手机端更新的记录已在服务端 → 离线 PC 启动拉快照后自动追平；本机旧进度不回写服务端（记录仍归属手机） |
| ServerRestart_PersistsRecords_AndSeqContinues | 停止并重启服务端进程（同一数据目录）→ 记录保留、`seq` 续增 |
| ManualSync_And_DisabledStates | 未配置密钥/未启用状态；立即同步上传本机新进度并在服务端可查；应用远端更新并回写本地；关闭开关禁用 |
| InvalidServer_ReportsErrorState_And_RecoversAfterFix | 非法服务器地址进入 Error 状态并显示“同步配置有误”，修正后重启恢复 Connected |
| Sync_SettingsView_Headless_SaveTestAndManualSync | 离屏设置页：同步区回显设置、状态“已连接”与设备列表、测试连接成功/失败文案、保存并应用重连、开关启停、立即同步上传并校验服务端记录、截图 sync01/sync02 |
| Sync_Reader_RealtimeFromPhone_AndLocalFlipAutoUpload | 离屏阅读器 + 真实服务端：手机端推同章 90% → 阅读器自动跳到最后一页并 Toast“已同步来自「手机」”；推第 2 章 35% → 自动换章到第 2/2 章并按页落位、保持远端时间；服务端记录仍归属手机（不回推）；本机点击翻页 → 去抖后自动上传、记录归属书房PC；本机设备记录回灌被忽略；截图 sync03 |

同步服务端单元测试（Python，13 项，仅本地部署环境运行、脚本不随仓库分发）：健康检查免鉴权；缺失/错误密钥 401 与 X-Sync-Token 头；推拉往返与键计算；键归一化；`chapterTime` 新者胜出；幂等重复推送；9 类参数校验 400/404/坏 JSON/坏 since；长轮询被推送唤醒（<1.5s）与超时返回空；`since` 超前 reset 全量；状态与设备列表（含平台）；重启持久化与 seq 续增；令牌文件加载。

## 3. 截图与目视检查

- （v1.3.0）新增同步截图 sync01_settings_window（设置窗口）、sync02_settings_sync_card（同步卡片：开关/服务器/密钥/设备名/指纹/保存并应用/测试连接/立即同步/已连接状态与设备）、sync03_reader_remote_applied（阅读器收到手机端进度后的章标题、进度与 Toast）；已目视检查同步卡片布局与文字无截断/重叠。
- 离屏渲染截图 42 张位于 `scratch\_tmp\headless-shots\`（测试数据目录为临时目录，已清理）；关键截图归档于 `docs\misc\legado-pc\screenshots\`（含阅读菜单/滚动模式菜单、TTS：播放高亮/暂停/续章/夜间、阅读器朗读设置、设置页 TTS 区域、TTS 服务编辑窗口）。
- 已逐张目视核对浅/深色主界面、阅读器 5 套主题/滚动/字号变化/恢复、目录与设置抽屉、书源编辑器测试步骤、替换规则编辑器、详情/书签/规则说明/换源等对话框，修正发现的问题：
  - 书架进度条只读属性被 WPF `RangeBase.Value` 默认双向绑定导致模板实例化异常 → 改为 `Mode=OneWay`；
  - 阅读器恢复进度在分页尚未稳定时被页面属性回调覆盖为 0 → 引入待恢复状态 + 轮询确认 + 回调门控；
  - 书籍详情批量缓存最后一次进度回调覆盖最终“缓存完成”状态 → 运行序号 + 完成标志防止过期回调；
  - 订阅页底部两个按钮重叠、源列表出现横向滚动条 → 调整布局并禁用横向滚动；
  - 搜索合并结果排序未体现“包含关键词优先” → 补齐精确/包含/其他分级排序；
  - （v1.1.0）朗读浮条位于顶部遮挡正文首行 → 移至底部浮层、阅读提示移至顶部；TTS 测试发现句子切分在句内空格处错误重置句首（英文句子丢失前缀）→ 修正切分算法并加入英文/小数/超长句用例；语速图标改为 “−/+” 文本避免字体缺字；
  - （v1.2.1）阅读菜单样式重做（分区标题、4×2 常用操作、章节宽按钮、朗读控制区、底部提示、自适应高度滚动），补齐菜单内 TTS 全部控制；停止按钮由 Ghost 改为 Secondary 与其他按钮一致；
  - （v1.2.0）旧透明 ClickZones 覆盖层在加载/错误状态会遮挡错误面板按钮、范围仅 18% 且无菜单 → 改为内容区 Preview 鼠标事件命中（左右 30% 翻页/翻屏、中部开关菜单、右键菜单、8 DIP 位移阈值区分拖选），新增阅读菜单卡片与顶栏 `⋯`；同时修复换源窗口候选列表未按“同名优先/来源名”排序导致的候选顺序不稳定（测试用例同步稳定）；
  - （v1.3.0 仓库整理）离屏 WPF 测试宿主将 `ShutdownMode` 设为 `OnExplicitShutdown`，避免窗口关闭触发 `Application` 退出导致后续 UI 用例连锁失败；本地缺少同步服务端脚本时同步端到端/离屏同步 UI 共 10 项通过 `ServerFactAttribute` 标记为 Skip 而非失败。

## 4. 未在沙箱覆盖的项（诚实说明）

- 真实显示器上的窗口拖拽、系统托盘/任务栏、DPI 缩放、多显示器全屏、键盘快捷键的物理按键路径未做桌面自动化（受“严禁调用用户桌面”约束）；相关逻辑通过离屏调用（翻页、章节切换、抽屉、主题、字号、进度恢复）与代码审查覆盖。快捷键处理函数与按钮共用同一业务方法。
- 朗读（HTTP TTS）：请求构建、模板求值、音频格式识别、缓存、重试、错误展示、控制器状态机、阅读器高亮/跟随/自动续章/定时、设置页管理与试听流程均通过真实 HTTP 测试服务器 + 假音频后端验证；生产音频后端 `MediaPlayerAudioPlayback` 仅编译与接口对齐验证，**未在沙箱内实际发声**（遵守不触碰用户桌面/音频设备），也未对真实公网 TTS 服务联调；用户需配置自己的 TTS 服务地址。
- 未对公网真实书源站点做联网测试（测试服务器内完整覆盖协议与规则）；公网可用性取决于用户导入的书源与网络环境。
- 实时同步：服务端、PC 客户端、设置页与阅读器实时应用/本机上报链路均在沙箱内以真实本地 legado-sync 服务进程端到端验证；ali01 线上服务已做公网健康检查/鉴权/证书指纹实测。Android 手机版完成源码重构与 APK 编译构建；未在真机/模拟器上触屏验证（遵守不触碰用户桌面与模拟器设备约束），手机端与 PC 端共用同一协议并被端到端测试覆盖。
- 阅读页点击/菜单测试通过内部命中处理函数（`HandleContentTap` / `HandleContentRightClick`）与菜单处理器驱动，未向真实窗口注入系统鼠标事件（遵守不触碰用户桌面/焦点约束）；鼠标事件到命中函数的路由由 Preview 事件绑定与代码审查覆盖。
