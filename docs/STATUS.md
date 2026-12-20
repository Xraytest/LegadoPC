# 交付状态 · 开源阅读 Legado PC v1.3.0（+ 手机版实时同步）

- 日期：2026-12-20
- 状态：**已完成并验证交付**（PC 端、同步服务端 ali01、手机版 Android 重构与 APK 构建均完成；范围边界见 COMPATIBILITY.md 与 SYNC.md）
- v1.3.0 变更（INP-2236「构建一个机制能够实时同步手机版和PC版的阅读进度（服务端用ali01），允许重构手机版」）：新增 legado-sync 阅读进度实时同步服务端（ali01 `https://47.114.118.194:18500`）、PC 端同步服务与设置页同步卡片、阅读器实时接收/上报，以及手机版（Android，`reference/`）的同步重构与 APK。

## 交付物

| 项 | 路径 / 值 |
| --- | --- |
| 公开仓库（GitHub） | https://github.com/Xraytest/LegadoPC （public，分支 `main`） |
| 源码仓库 | `D:\WorkSpace\projects\misc\legado-pc\`（本地 Git 仓库） |
| 发布目录（自包含 win-x64，v1.3.0） | `D:\WorkSpace\projects\misc\legado-pc\dist\win-x64\`（直接运行 `LegadoPC.exe`） |
| 发布压缩包（v1.3.0） | `D:\WorkSpace\projects\misc\legado-pc\dist\LegadoPC-1.3.0-win-x64.zip`（57.1 MB） |
| `LegadoPC.exe` SHA256（v1.3.0） | `400409c07c53ace1a588b0ca2880244454468f2286e87a41ba5ace31996dff13` |
| `LegadoPC-1.3.0-win-x64.zip` SHA256 | `f03a77c0198ca17e74d6e9d6f8a6b193b25553b96cbb94241b874de5d716ba0b` |
| 桌面快捷方式 | `C:\Users\cheng\Desktop\开源阅读 Legado PC.lnk` → `dist\win-x64\LegadoPC.exe` |
| 同步服务端（ali01） | `https://47.114.118.194:18500` 的 legado-sync 同步服务；源码、部署脚本与服务端测试不进入公开仓库，仅保存在部署环境 |
| 服务端证书 SHA-256 指纹 | `DD:04:F5:3B:AD:2E:21:A4:97:72:A3:FD:BB:CE:B6:00:D7:5C:B0:EF:60:73:48:E4:96:08:C7:D3:40:3A:28:89` |
| 同步密钥 | 仅存于 ali01 服务端与本机 `%LOCALAPPDATA%\LegadoPC\settings.json`（不入仓库/文档） |
| 手机版（Android）源码 | `reference/`（上游 CCSSNE/legado 快照 + `help/sync` 重构 + 设置页同步分区） |
| 手机版 APK（Android，debug 签名，可直接安装） | `D:\WorkSpace\projects\misc\legado-pc\dist\LegadoPhone-3.26.122011-debug.apk`（32.0 MB，SHA256 `b039fa96efb15eef20891cbb0a50c878cf2bd373f8c591d83568e2db3438fca1`，package `io.legado.app.debug`，versionName `3.26.122011debug`，minSdk 21 / targetSdk 36；JDK 17 + Android SDK 36 + Gradle 8.13 构建，`BUILD SUCCESSFUL`） |
| 项目文档 | `D:\WorkSpace\docs\misc\legado-pc\`（README / ARCHITECTURE / COMPATIBILITY / TEST_REPORT / STATUS / SYNC / TTS_GSV_API_V2 + 43 张截图） |

## 验证结论

- 构建：`scripts\build.ps1` → Core / App / Tests 均 0 错误。
- 测试：`scripts\test.ps1` → 同步服务端 **13 / 13**（Python unittest，仅本地部署环境运行，服务端不随仓库分发）+ PC 端 **68 / 68**（规则引擎 18 + 服务集成 20 + HTTP TTS 单元 13 + 实时同步端到端 8 + 离屏 UI 5 + 离屏 TTS UI 2 + 离屏同步 UI 2），全部在沙箱内完成：不启动可见程序、不触碰用户桌面、不抢占焦点。同步测试在 127.0.0.1 随机端口启动本地 legado-sync 服务进程（本地无服务端脚本时自动 Skip）。
- 线上服务（ali01 公网实测）：`/health` 200；无密钥 `/legado-sync/v1/progress` 401；带密钥 `/status` 200；证书 SAN `IP:47.114.118.194, IP:127.0.0.1`、SHA-256 指纹与客户端内置默认值一致；端口 18500 公网可达。
- 部署后的 PC 应用：已重启运行 `dist\win-x64\LegadoPC.exe`（FileVersion 1.3.0.0），启动后已连接 ali01 同步服务并登记设备 `XRAY4668-LAPTOP`（platform=windows），已上传本机书架《宿命之环》第 534 章进度（服务器 `seq=1`、`books=1`）。
- 仓库卫生（INP-2247「服务端相关不要上传gh」）：同步服务端源码、部署脚本与服务端测试已从公开仓库及提交历史移除；服务端文件仅保存在本地部署目录（`.gitignore` 忽略），公开仓库仅包含客户端同步实现、测试与协议说明。
- 界面：新增离屏截图 `sync01_settings_window.png`、`sync02_settings_sync_card.png`、`sync03_reader_remote_applied.png` 并目视检查。

## 使用方式

### PC 端

1. 设置 →「阅读进度实时同步」：默认已填好服务器地址、证书指纹，本机已写入同步密钥并开启「启用实时同步」；状态显示「已连接 · 实时同步中 · N 台设备」及最近同步时间。
2. 阅读时翻页/换章自动上传；手机或其他设备更新本机当前阅读的书时，阅读器会自动跳到对应章节/位置并提示「已同步来自「设备名」的阅读进度」。
3. 可随时「测试连接」「立即同步」，或修改设备名称 / 关闭开关。

### 手机版（Android）

1. 安装 APK 后打开「备份与恢复（WebDAV 设置）」页，找到「阅读进度实时同步（legado-sync）」分区：填写与 PC 相同的 **同步密钥**（服务器地址与证书指纹已内置默认值），保持「启用实时同步」开启。
2. 打开任意已在书架的书阅读；进度变化会自动上报；另一端更新后手机端会自动跳转，正在阅读时实时刷新页面位置。

## 手机版 APK

- 文件：`dist\LegadoPhone-3.26.122011-debug.apk`（32.0 MB；本机 `D:\WorkSpace\projects\misc\legado-pc\dist\LegadoPhone-3.26.122011-debug.apk`）
- SHA256：`b039fa96efb15eef20891cbb0a50c878cf2bd373f8c591d83568e2db3438fca1`
- package：`io.legado.app.debug`（上游 debug 构建类型的 applicationIdSuffix），versionName `3.26.122011debug`，versionCode `10001`，compileSdk/targetSdk 36，minSdk 21，Android Debug 签名（`apksigner verify` 通过）。
- 构建：JDK 17（Temurin/Microsoft OpenJDK 17，工作区 `scratch/tools/jdk17`）+ Android SDK Platform 36 / Build-Tools 36 + Gradle 8.13；`./gradlew :app:assembleDebug` → `BUILD SUCCESSFUL`。
- 构建注意：Gradle/KSP 在 Windows 上要求工程与 Gradle 缓存同为 C: 盘（跨盘符触发 KSP `this and base files have different roots`），因此构建时把 `reference/` 复制到 `C:\Users\cheng\AppData\Local\Temp\legado-android-build\reference` 编译；仓库内 `reference/` 为同一份源码（含 `help/sync` 重构与设置页同步分区）。

## 明确的范围边界（已在文档声明）

- 同步范围是**阅读进度**（章节索引、章内千分比位置、章节名、进度时间及相关书目元数据）；书架增删、书源、书签、正文缓存不参与同步；两端需各自已有同名同作者的书。
- 手机 APK 在沙箱内完成源码重构与编译构建，未在真机/模拟器上做触屏验证（遵守不触碰用户桌面与模拟器设备约束）。
- 不内置任何书源、TTS 服务或内容；TTS 仅支持用户配置的 HTTP 服务（不调用系统语音）。书源登录 UI / WebView 渲染 / 本地 PDF、MOBI、UMD、AZW3 不在 PC 版范围；详见 `COMPATIBILITY.md`。
