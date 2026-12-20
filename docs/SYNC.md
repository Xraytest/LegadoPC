# 阅读进度实时同步（legado-sync · ali01）— 手机版 ↔ PC 版

> 需求：INP-2236 / REQ-245「构建一个机制能够实时同步手机版和PC版的阅读进度（服务端用ali01），允许重构手机版」。版本：Legado PC v1.3.0 + 手机版（`reference/` Android 重构）+ ali01 上运行的 legado-sync 同步服务 `https://47.114.118.194:18500`（服务端源码、部署脚本与服务端测试不随公开仓库分发，仅保存在部署环境）。

## 1. 目标与完成度

| 目标 | 实现 |
| --- | --- |
| 两端阅读进度实时同步 | PC 端 `ProgressSyncService` 与手机端 `ProgressSyncManager` 均通过 `/events` 长轮询接收推送：一端翻页/换章后去抖 600ms 上传，另一端**通常 1 秒内**收到并应用；正在阅读的书会实时跳页/换章并提示「已同步来自「设备名」的阅读进度」 |
| 服务端用 ali01 | 同步服务已部署并运行于 ali01 `0.0.0.0:18500`（HTTPS + 自签证书指纹钉扎 + Bearer 密钥），公网可达 |
| 允许重构手机版 | 手机版（`reference/` 下的 Android 工程）新增 `io.legado.app.help.sync` 包、改写 `ReadBook.saveRead` / `contentLoadFinish` / `contentLoadFinishAwait` / `App.onCreate`，新增设置页同步区，并重新构建 APK |
| 不引入 Web 技术到 PC | 仍为纯 WPF 原生界面；同步只是后台 HTTPS 长轮询（`HttpClient`） |

## 2. 总体架构

```
┌────────────────────────┐        HTTPS (Bearer token + 证书指纹钉扎)         ┌──────────────────────────────┐
│ Legado PC (WPF/.NET 9) │  POST /progress  (本机进度，去抖 600ms)            │  ali01 47.114.118.194:18500  │
│  ReaderWindow          │  GET  /progress?since=0  (启动/重连全量合并)       │  legado-sync 同步服务          │
│   └ ProgressSyncService├───────────────────────────────────────────────────►│  (HTTPS + Bearer 鉴权)        │
│     (Core/Sync)        │  GET  /events?since=N&wait=25  (长轮询，实时接收)  │  持久化记录 + 单调 seq         │
└────────────────────────┘◄───────────────────────────────────────────────────┤  唤醒全部挂起的长轮询           │
                                                                              └──────────────────────────────┘
┌────────────────────────┐  相同的 HTTP 协议，platform=android                 ▲
│ 手机版 Legado (Android)│◄──────────────────────────────────────────────────┘
│  ReadBook.saveRead     │
│   └ ProgressSyncManager│
│   └ ReadBook.applyRemoteProgress / applyPendingSyncPos
└────────────────────────┘
```

## 3. 数据模型与协议（`/legado-sync/v1`）

- 一条记录 = 一本书的阅读进度：`key, name, author, bookUrl, chapterIndex, chapterTitle, chapterPos(0..1000 千分比), chapterTime(客户端毫秒时间戳), totalChapters, deviceId, deviceName, version, updatedAt`。
- 书目标识：`key = sha1(NFC(去空白小写(书名)) + "|" + NFC(去空白小写(作者)))`，服务端统一计算；两端客户端按 (归一化书名, 归一化作者) 匹配本地书，因此 **PC 与手机用不同书源但同名同作者的书也能同步**。
- `POST /progress`：按 `chapterTime` 新者胜出；时间相同则内容相同幂等忽略、不同则后到者胜出。每次接受写入 `seq += 1` 并唤醒所有长轮询。响应里返回服务端权威记录，客户端据此在冲突时回写本地。
- `GET /progress?since=N`：返回 `version > N` 的记录；`since > seq` 返回 `reset=true` + 全量。
- `GET /events?since=N&wait=25`：长轮询，有更新立即返回，否则挂起至多 30 秒（返回空列表）。
- 鉴权：`Authorization: Bearer <token>`，`/health` 免鉴权。字段与长度严格校验，请求体 ≤1MB、单次 ≤200 条。

端点一览（前缀 `/legado-sync/v1`）：

| 方法与路径 | 说明 |
| --- | --- |
| `GET /health` | 免鉴权健康检查 |
| `POST /progress` | 推送本机进度（`deviceId/deviceName/platform/items`），返回权威记录与 `seq` |
| `GET /progress?since=N` | 拉取 `version > N` 的记录；`since > seq` 返回 `reset=true` + 全量 |
| `GET /events?since=N&wait=25` | 长轮询等待 `version > N` 的新记录（`wait` 0..30 秒） |
| `GET /status` | 服务状态、进度总数与已登记设备列表 |

## 4. 跨端位置单位换算

| 端 | 本机 `durChapterPos` 语义 | 换算 |
| --- | --- | --- |
| PC | 章内千分比 `0..1000`（`ComputePercent`） | 直接作为 `chapterPos` |
| 手机（Android） | 章内**字符偏移**（`TextChapter.getReadLength`） | 上传：`permille = durChapterPos * 1000 / 章节正文总长`；下行：`durChapterPos = permille * 章节总长 / 1000`（在 `contentLoadFinish` 当前章正文加载完成后、排版定位前换算） |

- 手机端把收到的远端千分比位置暂存于 `SharedPreferences`（`syncRealtimePendingPos`，键为 bookUrl），打开对应章节时由 `applyPendingSyncPos` 精确换算落位；本机再次翻页后清除。
- PC 端页模式下远端千分比会落到最近页（`ApplyRemotePermille`），并以实际页位置回写 `durChapterPos`。
- 换章时直接以 `chapterIndex` 定位，两端章节顺序一致即可（同一本书的目录在两端的章节序号相同）。

## 5. 实时机制与防回环

1. **启动（PC `Start()` / 手机 `restart()`）**：`pull(0)` 拉全量快照 → 逐条应用（`chapterTime` 更新者胜出）→ 仅推送"服务端没有或本机 `durChapterTime` 更新"的已读书 → 刷新设备列表 → 进入长轮询循环。
2. **本机变更**：PC 在翻页/滚动/拖动进度条/换章/关闭窗口时 `NotifyLocalProgress(book)`；手机在 `ReadBook.saveRead` 落盘后 `onLocalSave(book, durChapterPos, 章节长度)`。均去抖 600ms 后 `POST /progress`；失败保留待推送队列，下一轮循环自动重试（断网重连后自动追平）。
3. **远端变更**：长轮询返回 `items` → 跳过 `deviceId == 本机` 的记录（防回环）→ 匹配本地书 → `chapterTime` 更大才应用 → 更新本地数据库/`books.json` → PC 若该书在阅读器打开则 `ApplyRemotePermille` 或 `ApplyRemoteChapterAsync`（换章），手机若该书正在阅读则 `ReadBook.applyRemoteProgress`，否则只入库并刷新书架。
4. **不回推远端进度**：应用远端记录时保留其 `chapterTime`，且不触发本机推送（PC 打开书时也不刷新 `durChapterTime`；手机 `saveRemoteRead`/`applyPendingSyncPos` 只写库不上报），因此服务端记录仍归属原设备，不会两端乒乓。
5. **离线/重启追平**：PC 同步循环发现异常后指数退避（2s→30s）并重新拉全量；服务端记录持久化，重启后 `seq` 从持久化状态续增；`since > seq` 时客户端自动触发 `reset` 全量合并。
6. **退出前尽力推送**：PC `Stop()`/退出时若仍有待推送进度，最多等待 2 秒同步发出。

## 6. 服务端（ali01）

- 服务：部署于 ali01 `https://47.114.118.194:18500` 的 legado-sync 同步服务（HTTPS + Bearer 同步密钥）；**服务端源码、部署脚本与服务端测试不随公开仓库分发**，仅保存在部署环境。
- 鉴权：请求携带 `Authorization: Bearer <token>`；密钥仅保存在部署环境与各端本机设置中，**不写入仓库与文档**。PC 端写入本机 `%LOCALAPPDATA%\LegadoPC\settings.json` 的 `syncToken`，手机端在设置页「阅读进度实时同步 → 同步密钥」填写同一密钥。
- TLS：HTTPS 证书指纹钉扎，SHA-256 指纹 `DD:04:F5:3B:AD:2E:21:A4:97:72:A3:FD:BB:CE:B6:00:D7:5C:B0:EF:60:73:48:E4:96:08:C7:D3:40:3A:28:89`（客户端已内置默认值）。
- 持久化与可用性：进度记录持久化存储，服务重启后 `seq` 续增；本机翻页/换章后另一端通常 1 秒内经长轮询收到更新。
- 实测（公网）：`GET /health` 200；无密钥 `GET /legado-sync/v1/progress` 401；带密钥 `GET /status` 200；服务器证书指纹与客户端内置值一致；端口 18500 公网可达。

## 7. PC 端（LegadoPC v1.3.0）

新增/修改：

| 文件 | 说明 |
| --- | --- |
| `src/LegadoPC.Core/Sync/SyncModels.cs` | 协议模型与 `SyncState` |
| `src/LegadoPC.Core/Sync/ProgressSyncClient.cs` | HttpClient 客户端：Bearer、证书 SHA-256 指纹钉扎（留空指纹时走系统 CA 校验）、长轮询超时控制、错误消息本地化 |
| `src/LegadoPC.Core/Sync/ProgressSyncService.cs` | 同步循环（快照合并 → 推送 → 长轮询）、去抖推送、冲突回写、`ManualSyncAsync`、`TestConnectionAsync`、`NormalizeText/ComputeBookKey` |
| `src/LegadoPC.Core/Models/Models.cs` | `AppSettings` 新增 `syncEnabled/syncServerUrl/syncToken/syncCertFingerprint/syncDeviceName/syncDeviceId` |
| `src/LegadoPC.Core/Storage/DataStore.cs` | `SnapshotBooks()` |
| `src/LegadoPC.App/Services/AppServices.cs`、`App.xaml.cs` | 创建并启动/停止同步服务；版本 1.3.0 |
| `src/LegadoPC.App/Views/ReaderWindow.xaml.cs` | 翻页/滚动/进度条/TTS 跟随/换章/关闭时上报；订阅 `RemoteProgressApplied` 实时跳页或换章并提示；不把远端进度回推 |
| `src/LegadoPC.App/Views/SettingsView.xaml(.cs)` | 「阅读进度实时同步」卡片：启用开关、服务器地址、同步密钥、设备名称、证书指纹、保存并应用 / 测试连接 / 立即同步、实时状态与已登记设备 |
| `src/LegadoPC.App/MainWindow.xaml.cs` | 远端进度应用后刷新书架并提示 |

默认值：服务器 `https://47.114.118.194:18500`、内置证书指纹、设备名留空用计算机名、`syncEnabled=true`；密钥由部署时写入本机设置。设置页可随时修改并「测试连接 / 立即同步」。

## 8. 手机版（Android，`reference/` 重构）

手机版工程即仓库 `reference/`（上游 CCSSNE/legado 快照，已按同步需求重构）：

| 文件 | 变更 |
| --- | --- |
| `help/sync/ProgressSyncModels.kt`（新增） | 协议模型（与 PC/服务端字段一致） |
| `help/sync/ProgressSyncClient.kt`（新增） | OkHttp 客户端：Bearer、X509 指纹钉扎 TrustManager（SHA-256 与设置一致才信任）、长轮询 |
| `help/sync/ProgressSyncManager.kt`（新增） | 同步循环、去抖推送、快照合并、pending 千分比持久化、`manualSync()`、`testConnection()`、设备 ID/名称 |
| `model/ReadBook.kt` | `saveRead` 落盘后上报 `onLocalSave`；新增 `applyRemoteProgress(record)`、`saveRemoteRead`、`applyPendingSyncPos`；在 `contentLoadFinish` / `contentLoadFinishAwait` 的当前章加载完成后换算远端位置 |
| `App.kt` | 启动时 `ProgressSyncManager.restart()` |
| `constant/PreferKey.kt`、`constant/EventBus.kt` | 同步设置键与 `SYNC_STATUS` 事件 |
| `ui/config/BackupConfigFragment.kt`、`res/xml/pref_config_backup.xml`、`res/values*/strings.xml` | 设置页新增「阅读进度实时同步（legado-sync）」分区：启用、服务器地址、同步密钥、设备名称、证书指纹、测试连接、立即同步、同步状态 |

手机端默认值：服务器 `https://47.114.118.194:18500`、证书指纹同上、启用实时同步（未填密钥时状态显示「未配置同步密钥」且不联网）。
在手机 App 的「备份与恢复 / WebDAV 设置」同一页即可看到同步分区；填写同步密钥后自动重连并开始实时同步。

构建（本机已验证）：JDK 17 + Android SDK Platform 36 / Build-Tools 36，命令：

```bash
cd reference
./gradlew :app:assembleDebug
# 产物：app/build/outputs/apk/app/debug/legado_app_<版本>.apk
```

- 本机构建环境：JDK 17（`scratch/tools/jdk17`，Microsoft OpenJDK 17.0.21）+ Android SDK Platform 36 / Build-Tools 36 + Gradle 8.13（wrapper 缓存经 `mirrors.cloud.tencent.com/gradle` 预置）。
- 已产出 APK：`dist/LegadoPhone-3.26.122011-debug.apk`（32.0 MB，`BUILD SUCCESSFUL`，`apksigner verify` 通过，package `io.legado.app.debug`，versionName `3.26.122011debug`，minSdk 21 / targetSdk 36）。debug 构建类型的 `applicationIdSuffix=.debug` 使其可与已有 Legado 共存安装；正式分发可用 `assembleRelease` + 自备签名。
- Windows 构建注意：Gradle/KSP 要求工程与 Gradle 缓存在同一盘符（跨盘符会触发 KSP `this and base files have different roots`），若工程在 D: 而 Gradle 缓存在 C:，可把 `reference/` 复制到 C: 临时目录后执行 `./gradlew :app:assembleDebug`（源码完全相同）。

## 9. 测试（全部在沙箱内，回环地址，不触碰桌面/焦点）

| 套件 | 数量 | 覆盖 |
| --- | --- | --- |
| `LegadoPC.Core.Tests.SyncTests` | 8 | 键归一化与真实服务端一致、401/配置错误、推拉与长轮询实时性（<4s 内唤醒）、两台设备双向实时同步并落盘、离线设备启动追平且旧进度不回写、服务重启持久化与 seq 续增、手动同步与禁用态、错误地址恢复 |
| `LegadoPC.Core.Tests.HeadlessSyncUiTests` | 2 | 设置页同步区回显/测试连接成功与失败/开关/立即同步/截图；阅读器实时接收手机端同章与换章进度并自动跳转、不回推、本机翻页自动上传、本机回环忽略 |

PC 端同步测试会在本机随机端口启动本地 legado-sync 服务进程（`PYTHON_EXE` 可指定解释器，默认 `python`）；该服务端脚本不随公开仓库分发，本地缺失时这 10 项自动 Skip。部署环境的同步服务端另有 13 项 Python 单元测试（覆盖健康检查、鉴权、推拉、合并、校验、长轮询唤醒/超时、reset、状态与设备、重启持久化；仅在部署环境本地运行，不随仓库分发）。一次性完整运行：`scripts\test.ps1`。

## 10. 边界说明

- 同步范围是**阅读进度**（章节索引、章内位置、章节名、进度时间及相关书目元数据）。书架增删、书源、书签、正文缓存不在同步范围；两端需各自已有该书（同名同作者）才会应用进度。
- 章节序号依赖两端目录一致（同书同源）；若手机换了不同目录结构的书源，位置按章节索引对齐，章内千分比仍有意义。
- 服务端为单用户（一个同步密钥）；设备以 `deviceId` 区分，用于防回环与设备列表展示。
- 手机 APK 未在真机上触屏验证（沙箱约束：不使用用户桌面/模拟器）；编译产物与逻辑单元通过构建验证，协议与 PC 端完全共用并被端到端测试覆盖。
