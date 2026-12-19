# 交付状态 · 开源阅读 Legado PC v1.1.0

- 日期：2026-12-19
- 状态：**已完成并验证交付**（无未完成功能项；范围边界见 COMPATIBILITY.md）
- v1.1.0 变更：按用户要求（INP-2210 / INP-2211，REQ-236）完整重做朗读（TTS）——**移除系统语音合成（System.Speech），仅通过 HTTP 请求 Web TTS 服务实现**；新增 TTS 服务管理与测试、逐句请求/预取/缓存、阅读器朗读控制条、当前句高亮与自动跟随、语速/音量/定时、自动续章、试听；新增 15 项 TTS 测试（13 单元 + 2 离屏 UI），总数 57。

## 交付物

| 项 | 路径 / 值 |
| --- | --- |
| 公开仓库（GitHub） | https://github.com/Xraytest/LegadoPC （公开，分支 `main`，含 README、docs 文档与 35 张截图、reference 上游快照） |
| 源码仓库 | `D:\WorkSpace\projects\misc\legado-pc\`（本地 Git 仓库，含 `src/`、`tests/`、`reference/`、`scripts/`、`README.md`、`LICENSE`） |
| 发布目录（自包含 win-x64） | `D:\WorkSpace\projects\misc\legado-pc\dist\win-x64\`（约 134 MB，含 .NET 9 运行时，直接运行 `LegadoPC.exe`；已确认不含 System.Speech） |
| 发布压缩包 | `D:\WorkSpace\projects\misc\legado-pc\dist\LegadoPC-1.1.0-win-x64.zip`（57.0 MB） |
| `LegadoPC.exe` SHA256 | `34637b59b8c915e2ffea29265cc41881e8a289bd31b745ad91d0fb3c1d6d4120` |
| `LegadoPC-1.1.0-win-x64.zip` SHA256 | `747c70194516d966fdf0083f0d5f5455d7559f6e2008efb6b74dd42dc6a41d21` |
| 上游参考源码 | `reference/legado-android/`（https://github.com/CCSSNE/legado @ aa8819f，只读对照） |
| 项目文档 | `D:\WorkSpace\docs\misc\legado-pc\`（README/ARCHITECTURE/COMPATIBILITY/TEST_REPORT/STATUS + 35 张截图） |

## 验证结论

- 构建：`scripts\build.ps1` → Core / App / Tests 均 0 错误。
- 测试：`scripts\test.ps1` → **57 / 57 通过**（规则引擎 18 + 服务集成 20 + HTTP TTS 单元 13 + 离屏 UI 4 + 离屏 TTS UI 2），全部在沙箱内完成：不启动可见程序、不触碰用户桌面、不抢占焦点。
- 界面：35 张关键界面离屏渲染截图已归档并逐项目视检查（含 TTS 高亮/暂停/续章/夜间、朗读设置抽屉、设置页 TTS 区、TTS 服务编辑窗），修复了朗读浮条遮挡正文、句子切分空格重置等缺陷（详见 TEST_REPORT.md §3）。
- 发布：`scripts\publish.ps1` 生成自包含 win-x64 v1.1.0 发布目录与压缩包。

## 使用方式（TTS）

1. 「设置 → 朗读（HTTP TTS 服务）」→「添加服务」：
   - GET：`https://tts.example.com/speech?text={{encodeURIComponent(speakText)}}&speed={{speakSpeed}}`
   - POST JSON：地址 `https://tts.example.com/v1/audio/speech`，请求体 `{"text": {{JSON.stringify(speakText)}}, "speed": {{speakSpeed}}, "format": "mp3"}`
   - 请求头 JSON（可选），服务需返回 MP3 / WAV / M4A / WMA 音频流；可点击“测试服务”验证。
2. 阅读时点击顶部朗读按钮或按 `T`：底部出现朗读控制条（上一句/暂停继续/下一句/下一章/停止/语速 −+/定时 15·30·60 分），当前朗读句高亮并自动跟随翻页/滚动；设置抽屉可切换服务、语速、音量、预取句数、自动续章/高亮/跟随。
3. 其他功能使用方式同 v1.0.0。

## 明确的范围边界（非缺陷，已在兼容性文档声明）

- 不内置任何书源、TTS 服务或内容；TTS 仅支持用户配置的 HTTP 服务（不调用系统语音）。
- 书源登录 UI / WebView 渲染 / 音频图片文件型书源 / 自定义 RSS 规则 / 本地 PDF、MOBI、UMD、AZW3 / 云同步未包含。
- 详见 `COMPATIBILITY.md`。
