# PC 与设备协议 v1

当前设备端 0.4.0 已实现 USB / Wi-Fi 画面接收、温湿度心跳和 USB 按键语音；USB 显示已验收，扬声器传输/取消已实机验证，完整云端语音待配置密钥验收。Wi-Fi 语音未实现。

## 连接

- PC 默认仅监听 `127.0.0.1:8765`。浏览器预览 `/ws/preview`，网易云插件 `/ws/music?token=...`。
- 板端 `/ws/device?token=...`，需要本地配置中的 deviceToken。启用局域网必须设置 enableLan，并在硬件联调阶段配置防火墙。
- 首版计划使用受信任局域网上的 WebSocket。当前未实现 TLS，不能直接暴露到互联网。
- 断线后板端重连；连接后立即发送 heartbeat，此后每 2 秒发送一次。PC 超过 6 秒没有设备心跳标记离线。
- 密钥不写日志。云端 API Key 只保存在 PC。

## 二进制消息

一个完整 WebSocket 消息是一帧，整数为小端，头长 12 字节。

| 字节 | 内容 |
|---|---|
| 0–3 | ASCII `DESK` |
| 4 | 版本 `1` |
| 5 | 类型：1 屏幕、2 PCM |
| 6–7 | 保留，写 0 |
| 8–11 | uint32，屏幕序号或语音 streamId |
| 12 起 | 数据体 |

屏幕是 400×300，逐行从左到右，每字节高位像素在前，1 黑、0 白；数据体正好 15000 字节。PC 每 500 ms 发送完整帧，中文字体在电脑上渲染。固件只展示最新完整帧，不能在半帧到达时刷新。

PCM 是有符号 16 位小端单声道。`voice.begin` 可携带 `sampleRate`（16000 或 24000），省略时使用 16000；实体固件当前上传 24000，浏览器上传 16000。PC 下传 24000 Hz。数据体必须为偶数字节。旧 streamId 的音频应立即丢弃，不能混入新的回答。

## 文本消息

PC 连接握手：`{"type":"hello","v":1,"width":400,"height":300,"inputSampleRate":16000,"outputSampleRate":24000}`。

设备心跳：`{"type":"heartbeat","temperature":24.5,"humidity":51}`，读数不可用时省略或 null。

按键语音流程：

1. 按下：设备清空旧播放，发送 `voice.begin` + 新的 streamId + sampleRate。0.4.0 只在实体 KEY 触发后缓存录音，最多 30 秒。
2. 收到同 streamId 的 `voice.ready` 才上传 PCM；松开后发 `voice.end`。
3. PC 发 `voice.output` 指定当前回答的 streamId，再发该 ID 的 PCM。
4. 收到 `voice.audioEnd` 表示音频发送完毕，设备播放缓冲全部排空后回 `voice.played`。
5. 用户中止发送 `voice.cancel`；PC 的 `voice.cancelled` 只取消匹配的 streamId。

电脑语音失败时显示 error 提示 5 秒，然后自动回到 idle 音乐/歌词页，不依赖新的按键或 voice.played。使用单调时钟计时，新的会话清除旧计时，活动中的聆听、思考及播放不会被旧错误提示超时打断。

断开连接也应关闭麦克风、清空音频队列。实现时必须将网络收包与音频播放分离，不能在 WebSocket 回调里阻塞等待扬声器播放。

## 音乐

所有消息携带 `v:1`，类型 hello / heartbeat / diagnostic / track / playback / lyrics。trackId 用字符串表示。positionMs 和 durationMs 用毫秒。切歌立即丢弃旧歌词；异步返回歌词必须携带原 trackId。

播放时间在 PC 端以单调时钟插值，暂停和 seek 重置时间锚点。超过 5 秒没有有效数据时停止假定音乐仍在播放，并标记数据过期。

音乐控制：电脑发送 `{"v":1,"type":"command","requestId":"32位小写十六进制ID","action":"searchPlay","args":{"query":"渡口","artist":"蔡琴"}}`。query 和 artist 至少有一个非空，最多 200 / 100 字。插件通过客户端原生搜索、权限信息与播放队列执行，原生播放进度推进后回复 `command.result`，包含相同 requestId、ok、message、trackId；失败返回 ok=false、error。电脑仅接受原连接的匹配回复，等待最多 12 秒，不自动重试。插件搜索最多 10 秒。

取消点歌或等待超时后，电脑向同一插件连接发送 `{"v":1,"type":"command.cancel","requestId":"原ID"}`；排队或搜索中的请求停止后续播放，已开始的播放不自动倒回。插件断线也取消在途搜索，迟到的结果不能发起播放。插件缓存最近 64 个请求结果，避免重复执行。

## USB 外层封包（0.2.0）

ESP32-S3 原生 USB Serial/JTAG，Windows 本机当前 COM3。电脑助手托管 Python 串口桥接进程，通过本机 `/ws/device` 接入既有协议；配对密钥仅从标准输入传递，不放命令行。

外层头共 12 字节：ASCII `RLC1`、uint32 LE 载荷长度、uint32 LE IEEE CRC32（兼容 zlib，初值参数 0），随后为载荷。0.4.0 下行载荷支持 15012 字节屏幕消息、最多 4108 字节 DESK PCM 消息，以及最多 1024 字节 UTF-8 JSON 控制；上行支持心跳/语音事件 JSON 和 24 kHz 单声道 DESK PCM。

固件完整校验、绘制后回复 `{"type":"frame.ack","seq":123}`。电脑最多保留一帧待确认画面和一帧最新画面，避免显示过时积压；3 秒未确认或 8 秒无设备响应重新连接。固件不完整包超过 1 秒丢弃，5 秒无成功绘制则显示等待页。心跳包含 `firmware`、`frames`、`invalid`、`drawMs`，以及校验有效时的温湿度。桥接日志保留确认帧数和绘制计数，不记录配对密钥。

## Wi-Fi 配网与切换（0.3.0）

USB 外层新增最多 1024 字节 UTF-8 JSON 配网命令：`type=wifi.configure`，字段 `ssid`（1–32 字节）、`password`（8–63 字节）、`host`（RFC1918 IPv4）、`port`（1024–65535）、`token`（48 位十六进制字符）。固件完整验证后将单个 JSON 值提交至 `rlcd_network/config` NVS，返回 `wifi.configured` / `saved` 后重启。失败返回 `invalid_config` 或 `storage_error`，不覆盖有效配置。NVS 当前未启用加密。

Wi-Fi 使用 `/ws/device` 和同一屏幕协议。WebSocket 数据片段按总长、偏移累计，校验完整头部后送最新帧邮箱。USB 最后成功绘制距今不足 3 秒时丢弃 Wi-Fi 画面；否则取 Wi-Fi 最新帧。心跳新增 `transport`（usb / wifi / none）和 `wifi`（unconfigured / joining / connecting_pc / connected / pc_unreachable / network_not_found / wifi_disconnected / storage_error 等），电脑按各条连接独立维护在线时间。

当前配网由本地 Windows 窗口经 USB 完成；BLE 配网尚未实现。Wi-Fi 没有语音 PCM 收发功能，不能因连接成功就视为语音已完成。

## USB 语音队列（0.4.0）

KEY 按下后缓存最多 30 秒、24 kHz 单声道 16-bit PCM。只有收到同 ID 的 `voice.ready` 才上传，每块 960 字节；松开后上传完缓存再发 `voice.end`。BOOT 或新 KEY 请求清空当前输入/输出，发 `voice.cancel`。USB 5 秒无画面视为失联并停止录音/播放。

下行 PCM 拆成最多 4096 字节音频体，设备入队后返回 `audio.ack` / streamId；PC USB 桥最多等待一个音频确认，同时保留屏幕最新帧。音频队列有明确上限，电脑端按播放速度发送、最多提前约半秒，避免云端突发音频积压。固件播放使用独立任务，4 秒环形缓冲；播放完毕并排空 DMA 后才发 `voice.played`。取消的最近 8 个 ID 被拒绝，避免迟到的 `voice.output` 再次打开旧回答。

心跳额外包含 `voice`、`micRms`、`recordedBytes`、`playedBytes`，用于检查设备状态，不包含录音内容。未按 KEY 时 `recordedBytes` 不增加。底层音频时钟为 24 kHz 双通道，上传选取一个麦克风通道、播放将单声道复制到两个槽。

## 本地唤醒（0.6.0）

下行 `{"type":"device.wake","enabled":true}` 控制固定词“小豆包”的本地识别。电脑根据 USB 心跳中的 `wakeCapable` / `wakeEnabled` 与已保存的 `AgentOptions.WakeEnabled` 对比，持续同步直到设备状态一致；设备重启、电脑重连后自动恢复。旧固件与仅 Wi-Fi 连接不显示唤醒已就绪。配置消息不得清除正在播放的 USB 音频队列。

唤醒后继续使用 `voice.begin` → `voice.ready` → PCM → `voice.end` 协议。录音只在 KEY 按下或本地唤醒成功后增加，待机声音不上传。自动录音检测到说话后停顿 1 秒发送，5 秒无有效语音取消，最长 30 秒。回答期间暂停识别，播放完毕/取消后冷却 1 秒。

心跳另含 `wakeCount`（已触发次数）、`wakeCues`（0.6.1 起，双提示音完整写入扬声器的次数）、`wakeDropped`（识别队列丢帧）、`wakeMaxUs`（最慢推理微秒数）。这些诊断不含音频或识别文本。0.6.1 自动录音等待本地提示音全部写入并留出 DMA 排空时间，避免截断提示音或过早收音。

## 电脑网页通用 API 配置

### 连续对话（0.7.0，Agent Plan）

`AgentOptions/AgentInput` 新增 `continuousEnabled`（布尔，旧配置默认 false），由 `/api/agent/config` 读写，保存取消旧会话。需同时开启 `wakeEnabled`。

板端 `voice.begin` 新增 `automatic` 与 `continuation`：首次唤醒为 true/false，回答后的自动录音为 true/true，KEY 为 false/false。电脑仅接受物理设备连接的自动录音标记。

电脑的 `voice.audioEnd` 新增 `continueListening`，仅唤醒触发、开关开启且非结束指令时为 true。板端必须核对当前输出 streamId，等待音频和 DMA 完成、发出 `voice.played` 后再延迟 500 毫秒播放提示音，并开启新 streamId。自动追问等待语音 8 秒；检测到语音后仍停顿 1 秒发送、最长录音 30 秒。旧固件忽略新字段，保留单轮行为。

电脑仅在相同连接、前一轮已确认播放且允许追问、12 秒内收到 continuation 时延续上下文，最多 6 对问答。未完成播放的回答不入短期上下文。退出、取消、超时、断线、配置变化及新唤醒清空上下文，长期记忆不受影响。回答结束的旧 streamId 取消信号不得中断新的追问。USB 心跳新增 `followupCount` 供实机验证，语音待机仍不上传声音。

### 原有配置接口

`GET /api/agent/profile` 读取角色设置；`POST /api/agent/profile` 整体保存 `name`（1–40 字符）、`customRole`（布尔）、`introduction`（最多 4000 字符，自定义开启时必填）、`memoryEnabled`（布尔）。保存使旧记忆提取任务失效，并取消当前语音会话；下一轮使用新角色和记忆开关。与 `/api/agent/config` 的模型、密钥及音色独立。

`GET /api/memory` 返回条目列表：`id/category/title/text/keywords/manual/updatedAt`。`POST /api/memory/save` 接受可空 `id`（空则新增），`category/title/text/keywords`；`title` 可留空且最多 80 字符，`text` 为 1–1500 字符，`keywords` 最多 500 字符。`POST /api/memory/delete` 使用 `id` 删除单条，或 `all:true` 清空。`GET /api/history` 读取最近 30 天文字记录，`POST /api/history/clear` 清空文字。管理接口限本机，POST 沿用 `X-Desk-Client`、Origin 和 Host 校验。

本机 `GET /api/state` 新增 `computerAudio`（volume 0–100 或 null、muted、status）。`POST /api/computer/volume` 接受且仅接受一个操作：`{"value":50}`、`{"step":-10}`、`{"muted":true}`；通过 Windows 默认多媒体输出的主音量接口执行并返回读回值。读取失败显示未知，控制失败报错，不影响开发板音量或网易云内部音量。

`POST /api/temperature/enable` 请求 Windows UAC 启动独立温度采集器，重复调用不重复启动。首次驱动安装使用项目的 `启用CPU温度.cmd`。读取状态通过 `metrics.cpuTemperature` 和 `metrics.cpuTemperatureStatus` 返回。这两个新增 POST 接口沿用仅本机、Origin/Host 与 `X-Desk-Client` 校验。

`GET /api/assistant/config` 返回回答来源、模型、接口前缀、音色和 `hasApiKey` 标志，不返回密钥或密文。`POST /api/assistant/config` 接受 `chatMode`（openai / codex）、`chatModel`、`shared` 连接、`asr` 和 `tts` 配置。连接包含 `baseUrl`、可选 `apiKey`、`clearApiKey`；语音项包含 `useShared`、`model`、独立 `connection`，TTS 另含 `voice`。空密钥保留旧值，清除标志移除旧值；改变主机需重填或清除。配置限 32 KiB，使用 Windows DPAPI 加密密钥后写入 `.local/assistant.json`，保存取消当前对话并立即生效。

这些管理接口只允许本机，POST 需要 `X-Desk-Client: preview`，检查 Host 和 Origin；局域网设备不能读取或修改配置。`POST /api/assistant/test/chat|asr|tts` 分别验证文字响应、短静音 WAV 上传和 PCM 合成。TTS 测试转换为 WAV 返回网页试听，不自动播放到开发板。

`voice.ready` 现在表示电脑录音缓存已就绪。收到 `voice.end` 后，将 PCM 包装为相同采样率的 WAV，multipart 上传 `/audio/transcriptions`，读取 JSON `text`；随后调用 `/chat/completions`（SSE，支持 JSON 回退）或本机 Codex；回答分句调用 `/audio/speech`，请求 24 kHz 原始 PCM。拒绝已识别的封装音频格式和不完整采样，不做重采样。取消识别时不会启动后续聊天/播放。配置和完整录音不会通过 USB 下发到开发板。
