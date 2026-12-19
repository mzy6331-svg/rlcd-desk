# 来源与兼容边界

原生播放事件名称、网易云 3.x React store 定位和歌词接口的参考来源：

- https://github.com/Steve-xmh/amll-bncm-ws-connector
- `src/music-context/v3.ts`
- `src/utils/channel.ts`
- `src/lyric/provider.tsx`

上游版权属于 Steve Xiao / SteveXMH 及贡献者。上游仓库根许可证为 AGPL-3.0；部分文件头保留 GPLv3 描述。本连接器及其修改以 AGPL-3.0-only 提供，附带上游完整 LICENSE。未复制其音乐音频采集、FFT 或 UI 框架代码。

网易云 3.x Redux 播放控制 action 名称和状态字段另参考 apoint123 及贡献者的 GPL-3.0 项目：https://github.com/apoint123/inflink-rs ，`packages/frontend/src/adapters/v3/adapter.ts` 与 `packages/frontend/src/utils/webpack.ts`。本项目自行实现指令范围检查、状态确认、音量恢复及请求去重。

2026-09-25 按歌名/歌手点歌已在本机网易云 3.1.39 验证：通过客户端自身搜索接口、原生曲目格式转换与队列 action 播放，保留原队列并等待实际播放进度推进后确认。仅从匹配结果中选择当前账号具有完整播放权限的曲目；不修改权限，不提取或转发账号凭据。搜索在 10 秒内取消或超时后不再发起新的播放。内部模块发生变化时明确报未适配，不能推断兼容其他版本。

BetterNCM 加载器取自作者官方 1.3.4 Release。它的 README 只列 2.10–3.0 兼容范围，本项目没有据此声称已兼容 3.1.39。必须实机检查加载、歌曲变化、播放进度和歌词，并测试最小化、暂停、拖动与重启。

歌词请求使用网易云客户端内部接口，不是受支持的开放 API。无歌词、接口变化或网络失败必须如实显示，不保证所有曲目可用。
