# GPT-SoVITS api_v2 对接样本（Legado PC · HTTP TTS）

> 依据：`D:\WorkSpace\projects\voice\GPT-SoVITS\api_v2.py`（工作区本地克隆，v5dev 配置）、`docs\voice\GPT-SoVITS\ISTINA_V5.md §3` 实测记录、`data\istina_jp\metadata.json`。
> 日期：2026-12-19 ｜ 关联 REQ-236 / REQ-239（HTTP TTS 服务配置）。

## 1. 服务启动与地址

- 基地址：`http://127.0.0.1:9880`（默认 `-a 127.0.0.1 -p 9880`，配置 `GPT_SoVITS\configs\tts_infer.yaml` 的 `custom` 段 = **v5dev**：`s1v3.ckpt` + `gsv-v5-pretrained\s2Gv5dev.pth`，CUDA/fp16，48 kHz）。
- 启动：在 `D:\WorkSpace\projects\voice\GPT-SoVITS` 运行 `.\go-api_v2.bat`（等价 `.venv\Scripts\python.exe -I api_v2.py -a 127.0.0.1 -p 9880 -c GPT_SoVITS\configs\tts_infer.yaml`）；首次加载权重约 8 秒。Swagger：`http://127.0.0.1:9880/docs`。
- 参考音频（工作区现有）：`D:/WorkSpace/projects/voice/GPT-SoVITS/data/istina_jp/audio/cn_001.wav`（日语，8.8 万字节级，约 10 s）；
  对应台词（`metadata.json` 的 `text_jp`）：
  `こんにちは。これからは私がこちらの当番になります。……複雑な表情ですね、そんなに私が頼りないですか？`

## 2. 接口要点（api_v2.py）

- `GET /tts`（查询参数）与 `POST /tts`（JSON 请求体）参数同名：
  - 必填：`text`、`ref_audio_path`
  - `text_lang` / `prompt_lang`：本工作区版本缺省或空串 → `auto`（多语种自动识别）；显式值可用 `auto`、`zh`、`ja`、`en`、`ko`、`yue`、`all_zh`、`all_ja`、`all_en` 等（按 v2 语言表校验）。`prompt_lang` 应与参考音频一致（cn_001 为 `ja`）。
  - `prompt_text`：参考音频对应台词（建议与音频内容一致，提升音色/韵律相似度）。
  - `media_type`：`wav`（默认，完整 WAV，`Content-Type: audio/wav`）/ `raw` / `ogg` / `aac`。**对接 Legado PC 用 `wav`**（我们的播放后端支持 WAV/MP3/M4A/WMA；ogg/aac 会被拒绝）。
  - `streaming_mode`：`false/0`（默认，整段返回）/ `true/2` 流式（首个块后 `media_type` 变 `raw` 分块传输）；**对接 Legado PC 必须保持 `false`**（按句整段取回音频）。
  - `speed_factor`：语速倍率，默认 `1.0`（约 0.2~2.0）；`text_split_method=cut5`、`top_k=15`、`top_p=1`、`temperature=1`、`batch_size=1`、`seed=-1` 等可省略。
- 响应：成功非流式 → `200 audio/wav` 完整音频；失败 → `400 application/json`（`{"message": "...", "Exception": "..."}`，如 `ref_audio_path is required`、`text is required`）。
- 其他端点：`GET /set_gpt_weights?weights_path=...`、`GET /set_sovits_weights?weights_path=...`、`GET /set_refer_audio?refer_audio_path=...`、`GET /control?command=restart|exit`。

## 3. Legado PC「HTTP TTS 服务」可直接填写的样本

Legado PC 模板变量：`{{speakText}}`（当前句）、`{{speakSpeed}}`（0~10，等于 5 + 语速设置，默认 5）、可用任意 JS 表达式。
语速映射：`speed_factor = clamp(speakSpeed / 5, 0.2, 2.0)`（默认 speakSpeed=5 → 1.0）。

### 方案 A：POST JSON（推荐）

- 请求方法：`POST`
- 服务地址：`http://127.0.0.1:9880/tts`
- 请求体模板：

```json
{"text": {{JSON.stringify(speakText)}}, "text_lang": "auto", "ref_audio_path": "D:/WorkSpace/projects/voice/GPT-SoVITS/data/istina_jp/audio/cn_001.wav", "prompt_text": "こんにちは。これからは私がこちらの当番になります。……複雑な表情ですね、そんなに私が頼りないですか？", "prompt_lang": "ja", "media_type": "wav", "streaming_mode": false, "speed_factor": {{Math.min(2, Math.max(0.2, speakSpeed / 5))}}}
```

- 请求头：留空（程序自动加 `Content-Type: application/json; charset=utf-8`）
- 超时：建议 `120` 秒（v5dev RTF 约 2.7，120 字长句可能超过 30 s；上限 300）
- 内容类型校验正则：留空即可（错误 JSON 会被自动识别并展示服务端消息）

### 方案 B：GET 模板

- 请求方法：`GET`
- 服务地址（URL 模板，一行）：

```
http://127.0.0.1:9880/tts?text={{encodeURIComponent(speakText)}}&text_lang=auto&ref_audio_path=D:/WorkSpace/projects/voice/GPT-SoVITS/data/istina_jp/audio/cn_001.wav&prompt_text={{encodeURIComponent("こんにちは。これからは私がこちらの当番になります。……複雑な表情ですね、そんなに私が頼りないですか？")}}&prompt_lang=ja&media_type=wav&streaming_mode=false&speed_factor={{Math.min(2, Math.max(0.2, speakSpeed / 5))}}
```

- 其余同上（超时建议 120 秒）。

## 4. 原生 HTTP 请求样本（cURL / 直接调用）

最小 POST（工作区 ISTINA_V5.md §3 已实测模式：仅 text/ref_audio_path/prompt_text，语言缺省自动）：

```bash
curl -s -X POST http://127.0.0.1:9880/tts \
  -H "Content-Type: application/json" \
  -d '{"text":"博士、おはようございます。","ref_audio_path":"D:/WorkSpace/projects/voice/GPT-SoVITS/data/istina_jp/audio/cn_001.wav","prompt_text":"こんにちは。これからは私がこちらの当番になります。……複雑な表情ですね、そんなに私が頼りないですか？","prompt_lang":"ja","text_lang":"ja","media_type":"wav"}' \
  -o out.wav
```

GET 示例（手工编码用 `--data-urlencode`，避免中文/日文直出）：

```bash
curl -s --get http://127.0.0.1:9880/tts \
  --data-urlencode "text=こんにちは、テストです。" \
  --data-urlencode "text_lang=ja" \
  --data-urlencode "ref_audio_path=D:/WorkSpace/projects/voice/GPT-SoVITS/data/istina_jp/audio/cn_001.wav" \
  --data-urlencode "prompt_text=こんにちは。これからは私がこちらの当番になります。……複雑な表情ですね、そんなに私が頼りないですか？" \
  --data-urlencode "prompt_lang=ja" \
  --data-urlencode "media_type=wav" \
  --data-urlencode "streaming_mode=false" \
  --data-urlencode "speed_factor=1.0" \
  -o out.wav
```

## 5. 注意事项

- 服务未启动时（9880 无监听）程序会提示网络请求失败；先运行 `go-api_v2.bat` 并等待权重加载完成。
- `streaming_mode=true` 返回分块 `audio/raw`，Legado PC 会判定格式不受支持，请保持 `false`。
- `ref_audio_path` 绝对路径使用正斜杠；参考音频与 `prompt_text` 必须对应同一段语音；避免使用 `cn_043`（wiki 日文台词字段实际为中文）。
- 速度更快可改用 v5turbo 权重（`gsv-v5-pretrained/s2Gv5turbo.pth`，4 步，RTF≈0.87）通过 `/set_sovits_weights` 切换或改 `tts_infer.yaml`。
