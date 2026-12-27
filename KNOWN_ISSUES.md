# KNOWN_ISSUES

> 先说结论：**协议层、存储层、AI 层、LocalApi 都做过离线验证（291 项断言 + 本地回环端到端 + 无窗口 UI 实例化冒烟）；但没有任何真实抖音账号的联网验证，也没有做点击式 GUI 手工验收。**
> 原因：开发环境里没有你的抖音 Cookie；我也没有代替你扫码/登录（那会操作你的账号与桌面）。所有真机行为需要你按 README 的步骤登录后逐项确认。

## 1. 未验证项（请在真机日志里确认）

| # | 项 | 风险点 / 排查 |
|---|---|---|
| 1 | WebView2 扫码 → 读 Cookie → 抓 token/uid | 页面改版可能让 webpack 模块 199927/599090/232543 失效；兜底 `sessionid` 仍可当 token。若 `profile/self` 也失败，粘贴 Cookie 时手填 uid |
| 2 | `2006` 会话列表 | 若返回空：看日志 `ImClient.LastDiag`（底部状态栏/日志页）；确认 `uid` 正确（信封 field 9 = uid）、`sessionid` 未过期；limit 固定 50 |
| 3 | `301` / `12048` 拉消息 | 若手机发消息桌面 2–4 秒内不出现：检查日志是否有 `NET:` 与 `cmd=12048 status=...`；游标存在 `config.json.Cursors`，换账号已自动清空 |
| 4 | 发送 / 引用 / @ / 图片 | 成功判据 `http 2xx && status_code=0 && status=0`；`checkCode=2` 可能是 8610 风控或字段被拒（蓝字卡配引用、缺 con_id）。图片上传 `Uploader` 的 STS/VOD 接口响应结构若改版会失败（日志/弹窗给 Error） |
| 5 | 图片解密 | 测试用的是自造 GCM 密文；真实消息请试带 `resource_url.skey` 的图片。若大量失败，检查 `skey` 是否仍是 64 位 hex、`origin_url_list` 字段是否改名 |
| 6 | 资料卡归属地/注册时间 | `profile/other` 限流 8~10 次：只会在 12h 缓存过期后重新请求；被限流时显示缓存或「拿不到」。`privacy/info/query` 只对本人 Cookie 有意义 |
| 7 | `605` 群成员 / 在线状态 | 在线状态字段号取 30、头像 40；若服务端改字段，会显示「未知/离线」 |
| 8 | AI 三个后端 | 抖音反代可能改参数/改字段；OpenAI 兼容端点需要 Base URL 末尾不带 `/chat/completions`（程序自己拼）；测试连接按钮在「AI 代聊」页 |
| 9 | `/sendmedia` 视频 | 需要封面（poster）可选；`vid` 来自 Apply 响应，若结构不同会为空 |
| 10 | 托盘图标 / 气泡通知 | 仅编译+冒烟；Windows 通知需系统允许托盘气泡。已提供顶部「静音通知」 |
| 11 | 发布 exe 双击启动 | 单文件自包含约 147 MB；首次启动会解压。若被杀软拦截请放行（未签名） |
| 12 | 撤回后多余「（空消息）」条 | 已修：撤回后服务端除改写原消息外，还会单独推一条正文为空的通知消息；聊天区、未读计数、托盘通知、AI 代聊统一忽略「空白条」（`MsgCard.IsBlankBubble`）。被撤回原消息的正文若被服务端清空，`Msg.Recalled` 也能凭 `RawKeep` 认出并显示原文。若仍看到多余气泡，请把该消息在「悄悄看」里的 JSON 与 msg_type 发我 |
| 16 | 外部 AI 思考强度（off/low/high/max） | 仅外部 API 三种 wire 生效：`openai-chat` 发 `reasoning_effort`（off→none、low→low、high→high、max→xhigh）；`openai-responses` 发 `reasoning.effort`（off→none、low/high/max 同名）；`anthropic-messages` 发 `output_config.effort`（low/high/max；high/max 时 `max_tokens` 上调到 8192/16384），off 发 `thinking:{type:"disabled"}`。各厂商私有字段（DeepSeek/Qwen/GLM 的 `thinking` / `enable_thinking` 等）未单独适配；接口若回 400/422 会自动去掉思考参数重试并在日志记一行，同一模型后续不再附带（按模型默认）。抖音反代与 DSH 后端不使用该设置；「测试连接」按当前所选档位发送 |
| 15 | 撤回消息显示「（已撤回的消息）」 | **防撤回只能保留本机在撤回发生前已经收到的原文**。若消息发出后很快被撤回（短于轮询间隔：活跃 2s / 后台 4.5s）、或撤回时软件没运行，`12048/301` 第一次拿到的就只有 `{"aweType":0,"text":"Recall Content Hided"}` 空壳（存档实测），服务端不再给原文，任何客户端都无法恢复。现在这类消息会标明「已撤回 · 撤回前本机未收到原文」，不再谎称「防撤回保留原文」。验证方法：保持窗口打开（可最小化），让对方发一条消息并确认界面已出现，再撤回 → 会带原文并标「已撤回 · 防撤回保留原文」 |
| 14 | 发送返回 8610（风控） | 这是抖音对账号的**临时发送限制**（原版 README 已记录同一段 JSON：`status_code:8610`、`raw_check_code:2`），不是程序 bug，也不影响 App/网页端其它功能与防撤回。现在会：弹窗直接说明原因与建议（不再只甩原始 JSON）；不再做换票/去引用重发（8610 时 checkCode 也是 2）；本地 60 秒冷却内不再发请求；自动暂停 AI 代聊（侧栏显示「风控已暂停（8610）」）并在日志记一行。恢复办法：停发、养号约 24 小时后再试；无需重装或重新登录 |
| 13 | 私聊昵称 / 头像补全（`ConvEnricher`） | 修复「私聊头像不显示、名称是纯数字」：登录后后台按 901 → 605 → App profile/other → 2015 → Web profile/other → Web im/user/info 依次补全，成功一个刷一个。若仍显示 `uid N` + 灰头像：看日志页有无 `sniff`/`Enrich` 行；常见原因是 `profile/self` 抓到的 uid 不对（605 拿不到 sec_uid）、或 `profile/other` 被限流、或头像 CDN 域名被网络拦截。补全失败会话 3 分钟后自动重试 |

## 2. 未做 / 简化（与 Android 原版的差距）

1. **GUI 交互验收缺失**：只验证了 App 资源加载 + `MainWindow` 构造 + `AiView.LoadFromConfig` + `SettingsView.LoadFromConfig` 不抛异常；没有实际点击过按钮、打开过网页、弹过对话框、看过托盘。
2. **Heat 群聊节律**（原版 `Heat.java`，24 小时倍率 + AI 总结）：未移植；`/heat` 返回固定形状并带 `"supported":false`。因此 `ImClient.paceRequest` 里没有乘 `Heat.rateNow()`（恒 1.0）。
3. **气泡装扮**（`Bubble.java`）：未移植；发送时不带 `a:chat_bubble`，也不解析对方气泡 ID 的展示（仅存 `PeerBubble` 原始串）。
4. **多渠道登录**（WorkBuddy / TRAE / 端砚 / 超级麦吉 / 豆包登录通道、`MagicSocketClient`、`ShenduanApi` 等）：未移植；只保留 WebView2 扫码 + 粘贴 Cookie。
5. **DSH 插件本体**（`douyinIM_for_dsh`）不随附：`AiBackend=dsh` 只是把消息推进收件箱并暴露 LocalApi；要真正回复需另装插件。
6. **视频 / 文件发送的桌面 UI 入口**：聊天页只做了图片按钮；视频 / 文件可通过 LocalApi `/sendmedia`（`kind=video|file`）发送，或「发包」页用已上传的 uri/skey 拼文件卡。
7. **HEIC / AVIF 原图显示**：WPF 不能原生解码 HEIC；`MediaCache` 仍会解密并按顺序回退到 large/thumb（WebP），只有全部拿到 HEIC 时气泡/悄悄看显示「已解密到本地缓存 + 路径」，可双击用系统看图打开（需系统有 HEIF 扩展）。
8. **表情 / 红包 / 合并转发 / 小程序等卡片**：只渲染为文字摘要卡（标签+标题+封面图）；不提供交互（不点开小程序、不领红包、不展开合并转发）。
9. **撤回状态即时性**：撤回后要等下一次轮询（301/12048 带回 `{"recalled":true}` 空壳）才出现「已撤回 · 防撤回保留原文」标记；在此之前仍显示原文（不影响防撤回本身）。
10. **`/core`**：返回 901 的原始 hex + 状态行（901 已空壳）。
11. **LocalApi `/inbox`**：无「取走锁」——`since` 之前未 `take` 的条目每次都会返回；插件按 `last` 递增 `since` 即可（与原版 `Inbox.take` 的原子取走略有差异，旧插件仍可工作）。`/take` 是幂等空操作；`/release` 只唤醒长轮询。
12. **LocalApi `/config`**：`promptHead/promptTail/fallback*/heat*/login*/apiKeyless` 等字段只是形状兼容（返回空/固定值）；`promptAll` 映射到 `config.AiPersona`。
13. **AutoReply 与原版的差异**：
    - 提示词：人设 + 协议段（改编自 `DEFAULT_PROMPT_ALL`），不是逐字复制 DSH 插件的全部提示；抖音反代只用人设（不塞协议段）。
    - 未实现扩展指令：`/算命`、`/cai`、`/new`、`/重置`、`/状态` 等。
    - 限速：全局 400ms 闸门 + busy/idle 700/2500；没有按会话的 `MIN_GAP_*` / 退避探测（`probeDue/backoffFor`）、没有 `pickMsgInbox` 探活（`MsgInbox` 固定 0）。
    - 触发时间闸：只处理「引擎启动前 5 分钟以内」以后的消息（防首屏全量历史被回复），启动瞬间的历史不触发。
    - 群成员昵称表：用 `Archive.names`（来自会话 2006 + 历史解析），新发言人若从未出现在会话名里会暂时显示 uid。
14. **被限流的 `get_by_user(200)` 回落策略**：原作是 12048 连续空轮就回落 301 探针；本工程没有做这个自动回落（12048 空轮时仅继续按正常节拍轮询）。
15. **`fillConvsFromMessages`（用 200 补全 2006 只有 50 个会话）**：未做；会话超过 50 个时列表可能不全（群聊/单聊各 50，按最近活跃）。本地存档里已有消息的旧会话会作为 ghost 挂回。
16. **撤回/编辑/已读回执**：不发送已读上报（2018）；未做 `set_chat_block` / 取关 / 退群按钮（`ImClient.LeaveConversationAsync` 已实现但 UI 未挂按钮，仅在资料窗口外未暴露）。
17. **安全**：`config.json` 明文保存 Cookie / Token / AI Key（与本地桌面工具惯例一致，请勿外传或同步到公开位置）。
18. **打包**：exe 未做代码签名、未压缩（147MB）；未配置应用图标（使用系统默认图标 / 托盘用系统图标）。

## 3. 可能的坑（排障提示）

- **网页端登录态与桌面端 token 不一致**：如果 `uid` 抓错（例如之前在同一个 WebView2 用户目录登录过别的号），粘贴 Cookie 时请手动核对 uid；或删掉 `%APPDATA%\DouIMDesktop\webview2\` 后重启再扫码。
- **8610 风控**：日志会打 `[8610 风控：建议关闭代聊养号一天]`；不是代码 bug。
- **首次全量同步**：12048 `version=1` 每轮最多 3 批（每批约 10 会话），历史很多时要多等几轮才追平；首轮历史只入库、不代聊、不计未读、不弹通知。
- **WebView2 运行时缺失**：Win10 老机器可能没有；安装 Microsoft Edge WebView2 Runtime，或直接用右侧「粘贴 Cookie」。
- **NuGet 被墙 / 代理**：`dotnet restore` 需要访问 api.nuget.org 下载 `Microsoft.Web.WebView2`；离线环境可从其它机器拷 `~/.nuget/packages` 的缓存。
- **SDK**：`global.json` 固定 9.0.321；若机器没有该 SDK 但装了更新的 SDK，把 `global.json` 版本改成已装的 9.x/10.x 即可（需仍能解析 net8.0 目标包）。
