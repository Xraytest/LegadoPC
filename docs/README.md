# 开源阅读 · Legado PC — 项目文档

> 2026-12-20 交付（v1.3.0：新增手机版 ↔ PC 版阅读进度实时同步，服务端 legado-sync 部署于 ali01）。将 [CCSSNE/legado](https://github.com/CCSSNE/legado)（开源阅读 Android 版）的核心能力以原生 Windows 桌面软件（C# / .NET 9 / WPF）重新实现，不使用 Electron / WebView / 浏览器内核等类 Web 技术。朗读（TTS）按用户要求仅通过 HTTP 请求 Web TTS 服务实现，不调用系统语音合成。

## 文档索引

| 文档 | 内容 |
| --- | --- |
| [ARCHITECTURE.md](ARCHITECTURE.md) | 工程结构、核心规则引擎移植细节、HTTP/Cookie/JS、存储、WPF 界面与阅读器实现、线程与状态恢复 |
| [COMPATIBILITY.md](COMPATIBILITY.md) | Legado 书源字段 / 规则语法支持矩阵，与 Android 版的差异与明确不支持范围 |
| [TEST_REPORT.md](TEST_REPORT.md) | 68 项 PC 自动测试（本地含 13 项部署端同步服务单测）的清单与结果、沙箱约束（离屏 UI 测试、不触碰用户桌面/焦点）、截图与验证证据 |
| [SYNC.md](SYNC.md) | 阅读进度实时同步机制：协议、服务端（ali01）接口、PC 客户端、手机版（Android）重构、跨端位置换算与测试 |
| [STATUS.md](STATUS.md) | 交付物路径、版本、发布包哈希、验证记录与已知边界 |
| [TTS_GSV_API_V2.md](TTS_GSV_API_V2.md) | 工作区 GPT-SoVITS api_v2 对接样本（Legado PC HTTP TTS 服务的 GET/POST 模板与 cURL 示例） |
| `screenshots/` | 离屏渲染生成的真实界面截图（43 张，含阅读菜单（含 TTS 控制区）、TTS 控制条/高亮/设置/服务编辑；v1.3.0 新增 sync01–sync03 同步设置与阅读器实时同步截图） |

## 代码与产物位置

- 源码仓库：`D:\WorkSpace\projects\misc\legado-pc\`（Git 仓库，见根目录 `README.md`）
- 手机版（Android，已重构加入实时同步）：`reference/`（上游 CCSSNE/legado 快照 + `help/sync` 同步模块）
- 同步服务端：运行于 ali01 `https://47.114.118.194:18500` 的 legado-sync 同步服务（源码与部署脚本仅保存在部署环境，不随公开仓库分发）
- 发布产物：
  - `dist/win-x64/LegadoPC.exe`（本机：`D:\WorkSpace\projects\misc\legado-pc\dist\win-x64\LegadoPC.exe`）（v1.3.0 自包含，无需安装 .NET 运行时）
  - `dist/LegadoPC-1.3.0-win-x64.zip`（本机：`D:\WorkSpace\projects\misc\legado-pc\dist\LegadoPC-1.3.0-win-x64.zip`）
  - 桌面快捷方式：`C:\Users\cheng\Desktop\开源阅读 Legado PC.lnk` → 指向 `dist\win-x64\LegadoPC.exe`

## 一句话能力清单

书架与阅读进度 · 本地 TXT/EPUB · Legado 书源规则引擎（HTML/CSS/XPath/JSONPath/JS/URL 模板/替换） · 多书源并发搜索与合并 · 发现分类 · 详情/换源/缓存 · 仿真翻页与滚动阅读器（5 套主题 + 自定义配色、字体排版、目录、书签、简繁转换、全屏） · 替换净化 · RSS/Atom 订阅 · **HTTP TTS 朗读**（服务配置/测试/试听、逐句高亮跟随、预取缓存、上/下一句、语速、定时、自动续章、阅读菜单内完整朗读控制区） · **点击切页与阅读菜单** · 浅色/深色主题 · ZIP 备份恢复 · **手机版 ↔ PC 版阅读进度实时同步**（legado-sync on ali01，长轮询秒级推送，设置页测试连接/立即同步/设备状态）。

## 沙箱测试约束（已遵守）

- 所有测试均在测试进程内运行，**未启动任何桌面程序窗口、未调用用户桌面、未模拟输入、未抢占焦点**。
- UI 测试通过进程内 STA 线程上的离屏 WPF 可视化树（`Measure/Arrange` + `RenderTargetBitmap`）完成渲染截图与交互逻辑验证。
- 详见 [TEST_REPORT.md](TEST_REPORT.md)。
