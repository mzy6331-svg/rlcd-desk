# Agent Plan 模型与音色选择

核对日期：2026-10-01。入口：电脑助手网页 → 豆包连接与唤醒。

选择“对话与指令模型”和“回答音色”，可先点击“测试所选模型”或“试听所选音色”。试用使用已保存的套餐密钥，不会更改实际配置；试听通过电脑扬声器播放。点击“保存豆包配置”后，开发板下一次对话使用所选模型和音色。

## Small 套餐对话模型

| 分类 | 模型 ID |
| --- | --- |
| 极速 | `doubao-seed-2.0-mini` |
| 标准 | `doubao-seed-2.1-lite`、`deepseek-v4-flash`、`glm-5.3-flash` |
| 进阶 | `doubao-seed-2.1-pro`、`doubao-seed-evolving`、`minimax-m3`、`glm-5.3`、`kimi-k2.7-code`、`kimi-k2.8-preview`、`deepseek-v4-pro`、`deepseek-v4.1-flash` |

默认保留 Mini。日常语音优先从 Mini 或 Lite 开始；GLM 5.3、GLM 5.3 Flash 和 Kimi K2.7 Code 的接口不接受关闭思考参数，已分别兼容，并给予思考时间与输出预算。这些模型可能需要更长等待。进阶模型的套餐消耗通常更高，具体系数以官方计费页为准。

Kimi K3 不属于 Small 的直接选用范围。即将下线的 Seed 2.0 Lite、Seed 2.1 Turbo 不加入新选项；`glm-latest` 是别名，不重复列出。图片模型 Seedream 不用于对话。

## 音色

目录收录官方“豆包语音合成模型 2.0”及其外语音色表，按 ID 去重后共 431 个，提供常用推荐、中文女声、中文男声、角色扮演、外语音色与全部分类。可按名称、场景、语言或 ID 搜索。筛选不会自动更换当前选择。

常用音色包括 Vivi 2.0、小何 2.0、云舟 2.0、小天 2.0、爽快思思 2.0、甜美小源 2.0、甜美桃子 2.0、邻家女孩 2.0 等。

音色目录不等于逐项账户可用性测试。已实测 Vivi、小何、云舟、小天、可爱女生、英文 Dacey 与日语音色；其他音色可先试听确认。外语音色适用于对应语种；方言标签表示音色能力，本页面暂未提供方言参数。声音复刻和语音 1.0 音色不混入此列表。

识别仍使用 `doubao-seed-asr-2.0`，合成仍使用 `doubao-seed-tts-2.0` 的 Agent Plan 专用接口。模型、音色与角色介绍、长期记忆分开保存，切换时不修改角色、记忆或唤醒词。

## 维护与验证

单一目录：`src/Desk.Bridge/agent-catalog.json`，嵌入程序后由 `/api/agent/catalog` 提供给网页，并用于服务端保存和试听校验。更新目录前核对官方支持矩阵及音色版本，不根据名称猜测权限。

已验证 12 个模型的真实问答和开发板音量意图解析（独立测试数据，无实际硬件操作），并检查了网页试听不保存、保存后重新读取、筛选保留选择、失败保留草稿及移动端布局。

来源：[官方 Small 支持矩阵](https://docs.volcengine.com/docs/ark/agent-plan-personal-plan-overview?lang=zh)、[官方音色目录](https://docs.volcengine.com/docs/DoubaoVoice/Tonelist-1?lang=zh)、[语音接口说明](https://docs.volcengine.com/docs/DoubaoVoice/unidirectional-streaming-text-to-speech-http?lang=zh)、[套餐计费规则](https://docs.volcengine.com/docs/ark/agent-plan-personal-afp-credits-billing-rules?lang=zh)。
