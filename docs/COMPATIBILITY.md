# Legado 兼容性与范围说明

对照上游快照：`reference/legado-android/`（分支/提交 `aa8819f`，`app/src/main/java/io/legado/app/`）。

## 1. 书源实体字段

| 字段 | 支持 | 说明 |
| --- | --- | --- |
| `bookSourceUrl` / `bookSourceName` / `bookSourceGroup` / `customOrder` | ✅ | 作为书源主键、显示、分组、排序 |
| `enabled` / `enabledExplore` | ✅ | 控制搜索与发现 |
| `bookSourceType` | ⚠️ 部分 | 文本（0）完整支持；音频/图片/文件类型可导入但无对应播放器/下载器 |
| `bookUrlPattern` | ✅ | 搜索结果本身是详情页时按详情解析 |
| `searchUrl` / `ruleSearch` | ✅ | 含 `checkKeyWord` 字段解析（字段保留；不强制校验） |
| `exploreUrl` / `ruleExplore` | ✅ | `名称::地址` 多行/`&&` 分隔、JSON 数组（title/url）、`<js>`/`@js:` 动态生成 |
| `ruleBookInfo` | ✅ | `init`（重设解析根）、`name/author/intro/kind/lastChapter/updateTime/coverUrl/tocUrl/wordCount/canReName/downloadUrls` 均解析；`downloadUrls` 仅解析不下载 |
| `ruleToc` | ✅ | `chapterList`（`-`/`+` 前缀）、`chapterName`、`chapterUrl`、`isVolume`、`isVip`、`isPay`、`updateTime`、`nextTocUrl`（单页/多页并发）、`formatJs`（`index/chapter/title/gInt` 绑定） |
| `ruleContent` | ✅ | `content`、`title`、`nextContentUrl`、`replaceRegex`；`webJs/sourceRegex/imageStyle/imageDecode/payAction` 字段保留，`webJs` 依赖 WebView 不执行 |
| `header` | ✅ | JSON 对象或 `Key: Value` 行文本 |
| `enabledCookieJar` | ✅ | Cookie 始终按域持久化（等效开启） |
| `jsLib` | ✅ | 每次 JS 求值前载入 |
| `loginUrl` / `loginUi` / `loginCheckJs` | ⚠️ 部分 | `loginCheckJs` 执行（返回值作为新响应体）；无登录 WebView 界面 |
| `coverDecodeJs` | ❌ | 未实现封面二进制解密 |
| `concurrentRate` | ❌ | 未做每源限速（全局并发搜索线程数与超时可设置） |
| `variableComment` / `bookSourceComment` | ✅ | 保留/显示注释；`@put/@get` 变量按次取会话可用 |

## 2. 规则语法

| 能力 | 状态 |
| --- | --- |
| `&&` 合并、`||` 回退、`%%` 交错 | ✅ |
| `@CSS:` 选择器 + `@属性/text`；默认 CSS 选择器（经 `@` 管道） | ✅（CSS 引擎为 Fizzler，支持标准 CSS3；` :eq/:first/:last` 兜底；`:lt/:gt` 等 jsoup 专有伪类不支持） |
| 传统写法 `class./tag./id./text./children`、末尾索引 `.0/.-1/!0/[..]/[a:b:c]/[-1:0]` | ✅ |
| `@text/@textNodes/@ownText/@html/@all/@属性/abs:` | ✅ |
| XPath：`/` 或 `@XPath:`，`&&/||/%%` 组合 | ✅（HtmlAgilityPack XPath 1.0；`//…` 与相对路径、`text()`、`@attr`） |
| JSONPath：`$.` / `$[` / `@Json:`，`@get`、`{{}}` 内嵌、过滤表达式 | ✅ |
| 正则模式（`getElements` 以 `:` 开头）、`##regex##replacement[###]` | ✅ |
| `{{JS}}`、`@js:`、`<js>`、`@put:{...}`、`@get:{...}`、`$1..$9` | ✅ |
| JS 对象：`java.*`、`cookie.*`、`cache.*`、`source/book/chapter/result/baseUrl/key/page` | ✅ |
| 递归嵌套 JS 规则 / `java.reGetBook` / `refreshTocUrl` | ❌（不支持的扩展函数调用会返回 null/空并记录日志，不中断解析） |

## 3. URL 规则

| 能力 | 状态 |
| --- | --- |
| `{{key}}`、`{{page}}`、`{{任意 JS}}`、`<1,2,3>` 分页 | ✅ |
| `@js:` / `<js>…</js>` 与 `@result` 拼接 | ✅ |
| `,{JSON}` 选项：`method`、`headers`、`body`（字符串/对象）、`charset`、`retry`、`type`（返回 hex）、`js`（改写 URL）、`webJs`/`webView`/`origin`/`serverID` | ✅ 解析；`webView:true` 不启动浏览器，仍走 HTTP（`webJs` 不执行） |
| 相对地址、`//`、`?`、`#` 处理；GET 查询参数按 RFC3986 规则保留/编码；POST 表单与 JSON/XML 请求体 | ✅ |

## 4. 内容处理与本地书籍

| 能力 | 状态 |
| --- | --- |
| 全局替换净化：正则/普通文本、标题/正文作用域、`scope` 书名/书源地址（含正则）、`excludeScope`、启用/排序、导入导出 Legado `ReplaceRule` JSON | ✅（正则带超时保护；非法正则跳过不影响其他规则） |
| 去除正文开头重复章节标题、可关闭替换净化（`useReplaceRule`） | ✅ |
| 简繁转换（繁→简、简→繁） | ✅ 使用 Windows NLS `LCMapStringEx` |
| 本地 TXT（UTF-8/UTF-16/GBK/GB18030 自动识别）与章节切分 | ✅ 支持自定义章节进度、刷新重扫、前言与无标题长文自动分节 |
| 本地 EPUB（EPUB2 NCX / EPUB3 Nav、封面、正文图片） | ✅ |
| 本地 PDF / MOBI / AZW3 / UMD | ❌ 未包含（Windows 上无原生解析库；不作为成品功能宣称） |

## 5. 其他 Legado 功能

| 功能 | 状态 |
| --- | --- |
| 订阅 RSS/Atom | ✅ 标准 RSS 2.0、Atom、JSON Feed；Legado 自定义 `ruleArticles/ruleContent` RSS 规则 ❌（字段不同，当前仅标准解析） |
| 朗读（TTS） | ✅ **仅 HTTP TTS 服务**：兼容 Legado `HttpTTS`（`id/name/url/header/contentType`，`url` 模板中 `{{speakText}}`/`{{speakSpeed}}`、已编码片段不二次编码、响应 JSON/text 视为错误并展示服务端消息、内容类型正则校验），并扩展 `method`（GET/POST）、POST 请求体模板（JSON/表单/文本，支持 `{{JSON.stringify(speakText)}}` 等 JS 表达式）、超时、启用状态、服务导入导出；音频格式支持 WAV/MP3/M4A/WMA（Windows Media Foundation 播放）。系统语音合成（System.Speech / OneCore）❌ 按用户要求不调用。Legado 的 `loginUi`/`loginCheckJs`/音频书源在线播放 ❌ |
| Web 服务 / WebDAV 同步 / 在线书源管理 / 朗读调试 / 正文校验（替换规则调试） | 不在 PC 版范围（已用：书源测试、规则速查、规则测试框、备份恢复替代核心验证需求） |
| 换源 | ✅ 同名/同作者/包含匹配候选，可搜索选择并失败回滚 |
| 离线缓存 | ✅ 详情页全量缓存、阅读时后台预缓存后续章节 |
| 多设备阅读进度实时同步 | ✅ v1.3.0：与手机版（Android）通过 legado-sync（ali01）实时同步阅读进度（章节/章内位置/时间）；多用户账号体系不在范围（单同步密钥 + 设备标识）；书架/书源/书签仍可用 ZIP 备份迁移 |

## 6. 结论

核心“书源驱动”阅读链路（搜索 / 发现 / 详情 / 目录 / 正文）、阅读体验、净化、订阅、朗读与数据管理均已完整实现并通过测试；上表“❌ / ⚠️”均为明确声明的范围之外能力，不影响已宣称功能的完整性。
