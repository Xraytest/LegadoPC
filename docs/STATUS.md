# 交付状态 · 开源阅读 Legado PC v1.2.1

- 日期：2026-12-19
- 状态：**已完成并验证交付**（无未完成功能项；范围边界见 COMPATIBILITY.md）
- v1.2.1 变更（INP-2220「菜单少了tts相关内容」、INP-2221「菜单样式不正确」）：重做阅读菜单样式并补齐完整 TTS 控制区——分区布局（头部、常用操作 4×2 磁贴、章节宽按钮、朗读（HTTP TTS 服务）控制区、底部提示），朗读区含实时状态、服务选择、开始/暂停/继续、上一句、下一句、停止、定时（关/15/30/60 分）、语速 −/+（显示 speakSpeed）；操作时菜单保持打开并与底部朗读条/高亮/设置实时联动；卡片高度随窗口自适应可滚动。
- v1.2.0：阅读页点击切页与阅读菜单；v1.1.0：纯 HTTP TTS 服务朗读（移除 System.Speech）；v1.0.0：首个成品。

## 交付物

| 项 | 路径 / 值 |
| --- | --- |
| 公开仓库（GitHub） | https://github.com/Xraytest/LegadoPC （public，分支 `main`，含 README、docs 文档与 40 张截图、reference 上游快照） |
| 源码仓库 | `D:\WorkSpace\projects\misc\legado-pc\`（本地 Git 仓库） |
| 发布目录（自包含 win-x64，v1.2.1） | `D:\WorkSpace\projects\misc\legado-pc\dist\win-x64\`（直接运行 `LegadoPC.exe`） |
| 发布压缩包（v1.2.1） | `D:\WorkSpace\projects\misc\legado-pc\dist\LegadoPC-1.2.1-win-x64.zip`（57.0 MB） |
| `LegadoPC.exe` SHA256（v1.2.1） | `653d60c6b00f4d8e3465125b2b2fb123a2dd6b5cdc2c52a06bbabd123f6d38e5` |
| `LegadoPC-1.2.1-win-x64.zip` SHA256 | `691aba3e398cd02809bac053dcb5559ebfbef412467af753a6b7a4db1c2195d4` |
| 桌面快捷方式 | `C:\Users\cheng\Desktop\开源阅读 Legado PC.lnk` → `dist\win-x64\LegadoPC.exe` |
| 上游参考源码 | `reference/legado-android/`（https://github.com/CCSSNE/legado @ aa8819f，只读对照） |
| 项目文档 | `D:\WorkSpace\docs\misc\legado-pc\`（README/ARCHITECTURE/COMPATIBILITY/TEST_REPORT/STATUS + 40 张截图） |

## 验证结论

- 构建：`scripts\build.ps1` → Core / App / Tests 均 0 错误。
- 测试：`scripts\test.ps1` → **58 / 58 通过**（规则引擎 18 + 服务集成 20 + HTTP TTS 单元 13 + 离屏 UI 5 + 离屏 TTS UI 2），全部在沙箱内完成：不启动可见程序、不触碰用户桌面、不抢占焦点。v1.2.1 扩展了菜单与 TTS 控制区断言（菜单内播放/暂停/继续/上下句/停止/定时/语速/状态/完成态）。
- 界面：40 张关键界面离屏渲染截图已归档并逐项目视检查（新菜单样式 m01–m04、菜单内朗读控制 t06、既有 TTS/主界面/对话框截图）。
- 发布与重启：按既定部署流程发布 v1.2.1 到 `dist\win-x64`，桌面快捷方式指向该目录，已重启应用；新进程 PID 428252 运行 `LegadoPC.exe`（FileVersion 1.2.1.0）。

## 使用方式（阅读菜单 · v1.2.1）

1. **打开**：单击页面中部、右键正文、顶栏 `⋯` 按钮或按 `M`。
2. **常用操作**：目录、书签列表、添加/移除书签、阅读设置、切换主题、全屏、缓存后续、返回书架。
3. **章节**：上一章 / 下一章。
4. **朗读（HTTP TTS 服务）**：
   - 状态行实时显示：未在朗读 / 正在朗读 · 第 x/y 句 · 服务名 / 已暂停 / 缓冲中 / 朗读完成 / 朗读出错；
   - 服务下拉切换当前 TTS 服务（朗读中切换会从当前阅读位置重启）；
   - 按钮：开始朗读（朗读中显示“暂停”，暂停时显示“继续”）、上一句、下一句、停止、定时（关 → 15 → 30 → 60 分循环）、语速 −/+（显示 `语速 ±n（speakSpeed）`）；
   - 操作时菜单保持打开并可连续控制；关闭菜单（点击空白 / Esc / 再次中部单击 / 右上角 ×）后朗读继续。
5. **切页**：单击正文左侧 30% 上一页、右侧 30% 下一页（滚动模式上下翻一屏）；也可用方向键/PageUp/PageDown/空格/滚轮。

## 明确的范围边界（非缺陷，已在兼容性文档声明）

- 不内置任何书源、TTS 服务或内容；TTS 仅支持用户配置的 HTTP 服务（不调用系统语音）。
- 书源登录 UI / WebView 渲染 / 音频图片文件型书源 / 自定义 RSS 规则 / 本地 PDF、MOBI、UMD、AZW3 / 云同步未包含。
- 详见 `COMPATIBILITY.md`。
