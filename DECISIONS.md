# DECISIONS（歧义与取舍记录）

按任务书要求：协议字段、cmd 号、请求结构一律以原版 Java 源码为准；有歧义时选最接近原版的行为并记录于此。

| # | 主题 | 决策 | 理由 |
|---|---|---|---|
| 1 | 构建 SDK | `global.json` 固定 **9.0.321**，用 SDK 9 构建 `net8.0` / `net8.0-windows`（目标框架仍是 .NET 8 LTS） | 本机只装了 8.0 运行时/目标包，没有 8.0 SDK（见 `dotnet --list-sdks`）；SDK 9 可正常解析 net8.0 目标包，实测 0 error |
| 2 | protobuf | 照 `Pb.java` 手写 `PbWriter/PbField/Pb.Parse`，不引入 Google.Protobuf / .proto | 与原版行为逐字节一致（`Vint` 0 省略、`Str` 空串省略、未知 wiretype 停止解析），且零依赖 |
| 3 | HttpClient | 单例 `Net.Http`（`SocketsHttpHandler`，`UseCookies=false`，自动解压），手工拼 `Cookie` 头；IM 请求独立 20s 超时 | 原版就是手工拼 Cookie；避免 CookieContainer 把不同域 cookie 混在一起 |
| 4 | IM 响应解析 | 只认 `ResponseBody`（信封 field 6）里的字段；`Resp.Ok` 要求 `StatusCode==0 && Body!=null`；网络错误返回 `Resp{ErrorDesc="network: ..."}` 不抛异常 | 与原版 `parseResp/postOnce` 等价；上层按空 body 统一处理 |
| 5 | 会话列表排序 | 合并 `conType=1` 与 `conType=2` 后，客户端按 `SortTime = max(lastTime, createTime) + (置顶?1e13:0)` 倒序 | 原版依赖服务端 sort=4 的顺序，但分两次请求（单聊在前、群聊在后）会破坏全局顺序；为了保证「最近活跃在最上面」在客户端重排（与原版注释里的目标一致） |
| 6 | 会话列表 `limit` | 固定 50（不翻页） | 原版实测服务端不吃 cursor，>50 静默 0 条；与 ImClient.java:1472-1493 一致 |
| 7 | 存 储 格式 | `archive/messages/*.jsonl`（一行一条 Msg JSON）+ `archive/orig.jsonl`（`{"k":"convId:msgId","v":"content"}`）+ `convs.json`/`names.json`/`peer_cache.json` | 任务书允许「按行文本或 SQLite」二选一；JSONL 无第三方依赖、易调试、追加写；字段语义与 Archive.java 等价（首次落盘、原文表不覆盖、每会话上限 4000 条） |
| 8 | 原文表预热 | `Archive.Init` 时加载 `orig.jsonl`，`LoadMessages` 对每条消息再 `ApplyKeep` 一次 | 对应原版 `warmOrig()`；确保重启后撤回消息仍显示原文 |
| 9 | 撤回空壳判定 | 沿用原版 `isRecalled` 的 6 个标记（`"recalled"` / `recall_content` / `Recall Content Hided` / `recall_msg` / `"is_recall":true` 及带空格写法） | 与 ImClient.java:2977-2984 一致 |
| 10 | 图片解密 | `AesGcm(key, 16)`：`key=hex(skey)`、IV=前 12 字节、cipher= `[12..^16]`、tag=末尾 16 字节；skey 非 hex / 长度不足 / key≠32 字节 → 原样返回；标签校验失败 → `null` | 与 ImgDec.java:70-92 一致 |
| 11 | 图片获取顺序 | `inline_pic`（明文 data URL）优先；否则 `origin → large → thumb` 解密链；HEIC/AVIF 只作最后兜底（WPF 不支持时显示缓存路径） | 与 MsgCard.java 的 `fillEncrypted/canDecrypt/encryptedChain` 一致；桌面端 WPF 无 HEIF 解码器 |
| 12 | 上传 | 文件也走 `FileType=image` + `public_image_config`；`Content-CRC32` 8 位小写；`EncryptionMode=3` + `EncryptionKey` 放 commit 的 **query**；AWS V4 签三个头 | 照 Uploader.java 的「五个坑」；image 也统一带 encryption 参数（原版注释称无害） |
| 13 | 重新发送逻辑 | 统一 `SendHelper.SendAsync`：`checkCode==2` 时重新 `get_ticket` 再发一次；聊天页引用发送失败再去掉引用重发 | 与 LocalApi.send 的重试顺序一致；对聊天页做了最必要的降级 |
| 14 | 引用 hint | 默认按 `ImClient.BuildRefHint` 生成（version/refmsg_type/nickname/content≤60 字/refmsg_uid/refmsg_sec_uid）；聊天页与发包页都带 hint | 原版注释明确空 hint 会丢引用；PC 端实际发的是 `ReferencedMessageInfo{hint}` |
| 15 | 轮询架构 | **单一 `PollService` 循环**消费 12048，并驱动 2006 刷新与 `AutoReply.HandleBatchAsync`；`AutoReply` 不再自带线程 | 原版是引擎线程 + UI ticker 共享同一 ImClient 与 Inbox；桌面端若两个循环各自调 12048 会互抢游标导致 AI 漏消息 |
| 16 | 节拍 | 未开 AI：活跃 2000ms / 静默 4500ms；AI 运行：busy 700ms / idle 2500ms（最近 60s 有消息即 busy）；2006 每 6 轮 + 首轮 + 手动；全局闸门 400ms（可关） | 照任务书 2.12 与原版 AutoReply.idleInterval / IdleMs/BusyMs；未做 Heat 倍率（见 KNOWN_ISSUES） |
| 17 | 12048 每轮批数 | 每轮最多 3 批（与 Java `maxBatch=3` 一致），`has_more=1` 继续推游标，下轮再翻 | 照 ImClient.java:3464 |
| 18 | 新消息未读/通知 | 仅当消息时间与当前时间相差 ≤600s 才累加本地未读并弹通知；首屏历史只入库 | 防止首次全量同步把历史消息全部计为未读/刷屏通知（原版由服务端 badge 与 Inbox 逻辑天然避免） |
| 19 | AI 触发 | 私聊全部；群聊仅 @ 我（可关 `groupAtOnly`）；命令仅自己/管理员（与 Java `z = mine||admin` 一致）；启动前 5 分钟以前的消息不处理 | 照 AutoReply.handle；时间闸取 Java 的 `startedAtMs - 300000` |
| 20 | AI 后端映射 | `douyin` 用 wire `douyin-search`（`DouyinReplyAsync` 两阶段压缩，System 仅人设）；`openai` 用配置的三条 wire（`AiBase` 自动补 `/chat/completions` 等后缀）；`dsh` 只推 Inbox 不生成 | 原版 DSH 模式就是 App 不调模型、插件经 LocalApi 回复；抖音反代要短关键词，故不传协议段 |
| 21 | 系统提示词 | 人设（`AiPersona`，默认 `Prompts.DefaultPersona`）+ `Prompts.ProtocolTail` + `[fd]` 开关说明；`[[card:web]]` / `[[card:at]]` / 数字类型卡片行 | 协议段改编自 `DEFAULT_PROMPT_ALL`（原版是给 DSH 插件用的长提示）；桌面端内置引擎需要自包含的卡片语法说明 |
| 22 | AI 回复卡片行 | `web` → 文本卡；`at` → `AtCard`（uid + text，con_id=当前会话）；数字 → 该 msg_type 的原始 JSON；解析失败退回文本 | 对应 `DEFAULT_PROMPT_ALL` 里对模型承诺的三种写法 |
| 23 | 蓝字回复 | 开启时对 AI 文本段使用 `AtCard(text, 触发者 uid, convId)`（infoType=1 蓝字跳转段）；LocalApi `/send` 在开关关闭时把带 `richTextInfos` 的 7 号包降级为纯文本 | 原版 `blueTextCard` 的具体 richTextInfos 细节在依赖类里未逐行照搬，这里采用与 Cards.AtCard 一致的蓝字结构并保留 `blueReply` 开关语义；非 AI 手动发送不受该开关影响（手动 `[[at:uid]]` 始终是显式 AtCard） |
| 24 | `/发包` | `Packet.Parse` 完全照 Packet.java；发送时 msg_type=7 且 content 不含 richTextInfos 则套 `Cards.Text` | 与原版 AutoReply 对 /发包 的处理一致 |
| 25 | 白名单语义 | 留空 = 所有会话；否则按「conversationId 或对方 uid」匹配后才允许 AI 回复 | 原版 Java 里白名单只写进 AppState，实际由 DSH 插件消费；桌面内置引擎按自然语义（只对名单内会话）实现并写入 DECISIONS |
| 26 | LocalApi 实现 | `TcpListener(IPAddress.Loopback)` 手写 HTTP/1.1（Content-Length + Connection: close），端口从配置向上探 20 个并回写配置 | 避免 `HttpListener` 在非管理员下需要 URL ACL；行为对齐 Java ServerSocket 版本（含 `/handshake` 不校验 key） |
| 27 | LocalApi `/inbox` | `wait=1` 用 `SemaphoreSlim` 挂起最多 `waitMs`（≤30s）；`dsh` 模式与其它模式都返回 `since` 之后条目（读即取走语义）；`/take` 空操作；`/release` 仅唤醒 | 原版 `Inbox.take` 是原子取走 + 锁；桌面端为兼容按 `since` 递增拉取的插件而简化，见 KNOWN_ISSUES |
| 28 | LocalApi `/send` 的 ref | 忽略（恒 0） | 照 LocalApi.java 注释（用户 m03698 要求删除自动引用）；自动引用改由内置引擎 `AutoQuote` + hint 实现 |
| 29 | `/heat` | 保留响应形状（pending/profile/rate/hours/multWorkday/multWeekend/files/note/noteAt），`supported:false`；POST 只记 note | Heat 统计非核心功能，时间有限；明确记录而非伪造数据 |
| 30 | 图片缓存 | `cache/` + key=`sha1(url|skey)[..24]` + 实际格式后缀；上限按 `CacheMaxMb` 按最后访问时间淘汰；`MediaCache.Trim` 在设置保存时触发 | 桌面端简化版 MediaCache；防重复下载用 `SemaphoreSlim` 按 key 串行 |
| 31 | 测试框架 | 控制台断言运行器（无 xunit/NUnit 依赖），同程序带 `--selftest` | 离线即可跑、少一个 NuGet 依赖；任务书只要求 `DouIM.Tests` 与命令行 selftest |
| 32 | UI 架构 | WPF + code-behind + 少量 `INotifyPropertyChanged`（仅 ConvItem）；不引入 MVVM 框架；弹窗（资料、悄悄看、看图、输入）用纯 C# Window | 减少 XAML 绑定复杂度与运行时风险；全部 UI 重写不照抄 Android 控件 |
| 33 | 依赖清理 | `DouIM.App` 启用 `UseWindowsForms`（托盘 `NotifyIcon`），并显式 `<Using Remove="System.Windows.Forms"/><Using Remove="System.Drawing"/>` | 不使用 WinForms 的隐式 using，避免 `UserControl/Brush/Image/Button` 等与 WPF 类型二义 |
| 34 | 消息 `PlainText` 去重 | 文本卡同时含顶层 `text` 与 `richTextInfos[0].text`：相邻相同片段只取一次 | 原版 Java `plainText` 首行 `pickText(str,0)` 命中即返回（等于只取第一段）；为兼容多段富文本，这里取「所有 `"text":"` 片段 + 相邻重复去重」，对单段文本结果与原版一致 |
| 35 | 资料窗口并发请求 | 逐项 `await`（未读数 → 成员/资料 → 归属地），不做原版的 6 线程池 | UI 场景一次只开一个资料卡，串行足够且更温和（避免并发打接口） |
| 36 | 托盘与关窗 | `ShutdownMode=OnLastWindowClose`；关主窗口即退出并停轮询 / 引擎 / LocalApi；托盘双击恢复 | 桌面端最简单可预期的生命周期；没有做「关闭到托盘」开关（见 KNOWN_ISSUES） |
| 37 | 返回 Edit/图片消息展示 | 图片消息发送成功后 1.6s 重新拉一次 301 用服务端下发的真实消息渲染（而非本地拼假 URL） | 服务端下发的图片消息带 skey/URL，只有拿到它才能走完整解密/展示链 |
| 38 | `Msg.TimeMs` | `CreateTime < 1e11` 视为秒并 ×1000，否则视为毫秒 | 兼容不同接口下发的时间单位（与原版 `normTime` 思路一致） |
| 39 | 私聊昵称 / 头像补全 | 新增 `Core/Profile/ConvEnricher.cs`，对 `Needs()` 的会话按原版顺序补：cmd 901 core_info → cmd 605 participants（sec_uid + Participant.40 头像）→ App profile/other → cmd 2015 get_info → Web profile/other → Web im/user/info；群聊缺 icon/owner/create_time 时补 901。补到的结果原地写回 `Conv` 并 `Archive.SaveName`，由 `MainWindow.OnConvEnriched` 刷新列表/标题并落盘；失败会话冷却 3 分钟再试。`Conv.DisplayName()` 增加 `IsPlaceholderName`（空 / 纯数字 / `uid N`）过滤并回退持久化昵称表，兜底显示 `uid N` 而不是裸数字 | 2006 会话列表对单聊基本不给昵称和头像（原版同样如此），不补这一步私聊列表只剩 uid 数字 + 灰头像；名称为纯数字是 `DisplayName` 直接回退 `ToUserId` 导致的。`Needs()` 排除 `Archived` 会话（会话已不在服务端，补了也白补）。`ChatsView` 改为每次 `SetConvs` 检查头像 URL 是否变化，补齐后能二次加载头像 |
| 40 | 撤回后的空白通知条 | `MsgCard.IsBlankBubble(Msg)`（`EffectiveContent` 为空/`{}`/`[]`/`null`）在聊天渲染、未读/预览/托盘通知、AI 代聊三处统一忽略；`Msg.Recalled` 增加「content 变空但 RawKeep 非空」判定，`EffectiveContent` 随之回退 RawKeep | 实测撤回后原消息保留但后面多一条「（空消息）」：服务端除改写原消息外还会单独推一条正文为空的通知条。没把它当消息显示，也不让它计未读/触发通知或代聊；同时防止服务端只清空原消息正文（不带 recalled 标记）时被当成空消息 |
| 41 | 发送 8610 风控处理 | `SendResult.IsRiskControlled`（同时扫 CheckMessage 与 Raw 里的 `status_code:8610`）；8610 时不做换票 / 去引用 / 降级文字重发；`SendHelper.DescribeFailure` 给出中文原因+建议；`ChatsView` 60 秒本地冷却并同时 `AutoReply.PauseForRisk()`；`AutoReply` 发失败遇 8610 自动暂停引擎 | 8610 是抖音账号级临时禁发（原版 README 同款 JSON），与软件无关；之前判断只查 `sr.Raw`，而 8610 JSON 实际在 `check_message` 里，导致既没提示又继续自动重发 2 次。重复重试只会加深风控，所以直接停手并自动暂停代聊 |
| 42 | 撤回无原文时的 UI 措辞 | `Msg.HasKeptOriginal`（Recalled 且 RawKeep 非空）；`ChatsView` 只在有原文时标「已撤回 · 防撤回保留原文」，否则标「已撤回 · 撤回前本机未收到原文」且气泡显示「对方/你撤回了一条消息，撤回前本机没收到原文」；`ConvItem.BuildPreview` 把 `Recall Content Hided` 预览改为「（撤回了一条消息）」 | 实测存档：软件离线期间发生的撤回，`RawKeep` 为空、Content 只有 `Recall Content Hided` 空壳。旧文案一边说保留原文一边显示「（已撤回的消息）」，误导用户以为防撤回失效 |
| 43 | 外部 AI 思考强度（off/low/high/max） | 新增 `AppConfig.AiThink`（默认 off）与 `ApiClient.Req.Think`；按 wire 映射：openai-chat → `reasoning_effort`（off=none、low=low、high=high、max=xhigh）；openai-responses → `reasoning.effort`（off=none、low/high/max 同名）；anthropic-messages → `output_config.effort`（low/high/max）且 max_tokens=4096/8192/16384，off 用 `thinking:{type:"disabled"}`；HTTP 400/422 时自动去掉思考参数重试一次，若重试成功则按 `wire|base|model|think` 记住不支持、后续不再附带；AI 页外部 API 面板新增下拉框并按 wire 实时显示映射提示 | OpenAI Chat Completions 没有 max 档（官方文档建议高一级用 xhigh）；Anthropic 新版以 `output_config.effort` 为推荐控制（旧 `budget_tokens` 只适用旧模型）；兼容服务五花八门，硬发未知字段易 400，兜底重试 + 记忆降级保证「最差等于旧行为」 |

## 原版里没照抄、但已确认「不适用桌面端」的部分

- `LoginActivity` 的 SSO / WebView 其它登录通道、`KeepAliveService` 前台保活、`DouimNotif` 读通知、`Dock` 悬浮球、`MagicSocketClient` 等 Android 专属或第三方平台通道 —— 任务书明确不要做。
- `EcdhExportActivity`、`CreditService`、`TraeLogin`、`ShenduanApi`、`LoginChannels`、`ApiCatalog` 等登录通道与积分服务 —— 桌面端不需要，且其 API key / 凭据来源与核心功能无关。
- `Heic.java` 纯 Java HEIC 软解 —— 桌面端不做软解（见 KNOWN_ISSUES 第 7 条）。
