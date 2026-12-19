# 交付状态 · 开源阅读 Legado PC v1.2.0

- 日期：2026-12-19
- 状态：**已完成并验证交付**（无未完成功能项；范围边界见 COMPATIBILITY.md）
- v1.2.0 变更（INP-2217 / REQ-239）：修正阅读页面点击切页与阅读菜单缺失——单击正文左/右侧可靠翻页（滚动模式上下翻一屏），单击中部、右键正文、顶栏 `⋯` 按钮或快捷键 `M` 打开**阅读菜单**（目录、书签列表、添加/移除书签、开始/暂停朗读、阅读设置、切换主题、全屏、缓存后续、上一章/下一章、返回书架）；点击空白、Esc 或再次单击关闭；改为内容区 Preview 鼠标事件命中（不再用透明覆盖层，修正其遮挡错误面板/滚动条与热区过窄问题）；换源候选排序稳定。新增 1 项离屏 UI 测试，全量 **58 / 58** 通过。
- v1.1.0：朗读完整重做为纯 HTTP TTS 服务（移除 System.Speech）。
- v1.0.0：首个成品版本。

## 交付物

| 项 | 路径 / 值 |
| --- | --- |
| 公开仓库（GitHub） | https://github.com/Xraytest/LegadoPC （public，分支 `main`，含 README、docs 文档与截图、reference 上游快照） |
| 源码仓库 | `D:\WorkSpace\projects\misc\legado-pc\`（本地 Git 仓库） |
| 发布目录（自包含 win-x64，v1.2.0） | `D:\WorkSpace\projects\misc\legado-pc\dist\win-x64-1.2.0\`（直接运行 `LegadoPC.exe`） |
| 发布压缩包（v1.2.0） | `D:\WorkSpace\projects\misc\legado-pc\dist\LegadoPC-1.2.0-win-x64.zip`（57.0 MB） |
| `LegadoPC.exe` SHA256（v1.2.0） | `8667726faaf542a51aca9a58bccc24ec301d9b3d070c806bdd512b6b47be4259` |
| `LegadoPC-1.2.0-win-x64.zip` SHA256 | `6d8c5727a40d80c2277051f30e1d04d8c89fd969ec991e855d3b4b3fd24942eb` |
| 桌面快捷方式 | `C:\Users\cheng\Desktop\开源阅读 Legado PC.lnk` → `dist\win-x64-1.2.0\LegadoPC.exe` |
| 旧版目录（v1.1.0，运行中进程占用） | `dist\win-x64\`（发布 v1.2.0 时检测到旧实例 PID 402300 正在运行，未强制结束；关闭旧窗口后该目录可删除） |
| 上游参考源码 | `reference/legado-android/`（https://github.com/CCSSNE/legado @ aa8819f，只读对照） |
| 项目文档 | `D:\WorkSpace\docs\misc\legado-pc\`（README/ARCHITECTURE/COMPATIBILITY/TEST_REPORT/STATUS + 39 张截图） |

## 验证结论

- 构建：`scripts\build.ps1` → Core / App / Tests 均 0 错误。
- 测试：`scripts\test.ps1` → **58 / 58 通过**（规则引擎 18 + 服务集成 20 + HTTP TTS 单元 13 + 离屏 UI 5 + 离屏 TTS UI 2），全部在沙箱内完成：不启动可见程序、不触碰用户桌面、不抢占焦点。
- 界面：39 张关键界面离屏渲染截图已归档并逐项目视检查（新增阅读菜单、主题切换后、菜单下一章、滚动模式菜单 m01–m04），修复点击切页/菜单缺失及换源候选排序问题（详见 TEST_REPORT.md §3）。
- 发布：v1.2.0 自包含发布目录与压缩包已生成；桌面快捷方式已指向新版本目录。

## 使用方式（阅读页点击与菜单）

1. **点击切页**：单击页面左侧 30% 区域 → 上一页；右侧 30% 区域 → 下一页（滚动模式下上下翻一屏）；也可用 `←/→`、`PageUp/PageDown`、空格、鼠标滚轮。
2. **阅读菜单**：单击页面中部 40% 区域、**右键正文**、顶栏 `⋯` 按钮或按 `M` 打开；菜单项：目录、书签列表、添加/移除书签、开始/暂停朗读、阅读设置、切换主题、全屏、缓存后续、上一章、下一章、返回书架。点击菜单外空白、`Esc` 或再次单击中部关闭。
3. 抽屉打开时点击正文会先收起抽屉；拖选文字（移动超过 8 DIP）不会触发翻页/菜单；双击不连续翻页。

## 明确的范围边界（非缺陷，已在兼容性文档声明）

- 不内置任何书源、TTS 服务或内容；TTS 仅支持用户配置的 HTTP 服务（不调用系统语音）。
- 书源登录 UI / WebView 渲染 / 音频图片文件型书源 / 自定义 RSS 规则 / 本地 PDF、MOBI、UMD、AZW3 / 云同步未包含。
- 详见 `COMPATIBILITY.md`。
