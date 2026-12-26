# 移植对照（Android Java → C# / WPF）

原版：`refs/douim/app/src/com/douyin/im/`（只读参考，未修改）。本工程为独立 C# 重写，不复制 Android 控件，UI 全部用 WPF 重写。

## 1. 文件映射

| 原版 Java | C# 对应 | 说明 |
|---|---|---|
| `Pb.java` | `Core/Protocol/Pb.cs` | 逐行移植：`PbWriter`（`Vint` 值为 0 不写 / `VintForce` / `Str` 空串不写 / `Sub` / `MapStr`）、`Pb.Parse` 返回字段列表 |
| `ImClient.java` | `Core/Protocol/ImClient.cs` | 信封、节流闸门、2006、301、12048、100、702、2005、211、605、2030、2015、652、609、901（诊断）、引用 hint、ext、防撤回钩子、流量统计 |
| `Cards.java` | `Core/Cards/Cards.cs` | 43 个 `Presets`（名称/msg_type/aweType/提示/示例/备注逐字对齐）+ 全部卡片 JSON builder + `FromPreset` 分发 + `CheatSheet` |
| `Packet.java` | `Core/Cards/Packet.cs` | `/发包` 解析与 `PickMsgType` / `AweToMsg` |
| `MsgCard.java` | `Core/Cards/MsgCard.cs` | 卡片归类、`Str/Num/ImageOf/CoverOf/UrlsOfAny/MatchBracket`、加密原图链、`PlainText/CardDigest/DisplayText/AtMe/MentionsMe` |
| `ImgDec.java` | `Core/Media/ImgDec.cs` | AES-256-GCM 解密（`AesGcm`）、格式嗅探、CDN 取图 |
| `Uploader.java` | `Core/Media/Uploader.cs` | STS、ApplyUploadInner、上传、CommitUploadInner、AWS V4 签名、CRC32、Functions |
| `ProfileApi.java` | `Core/Profile/ProfileApi.cs` | privacy/info/query、profile/other（App + Web 兜底）、profile/self、12h 缓存（`peer_cache.json`）、归属地中文映射 |
| `UidEra.java` | `Core/Profile/UidEra.cs` | 19 位秒级、号段表、short_id 上界、`Best` |
| `Archive.java` | `Core/Storage/Archive.cs` | 消息 JSONL、原文表 `orig.jsonl`、`ApplyKeep`、会话快照、昵称表、`MergeGhosts`、清空 |
| `AppState.java` | `Core/Storage/AppConfig.cs` + `ConfigStore.cs` | 桌面端需要的配置子集（登录态、LocalApi、轮询、AI、名单、缓存、游标）；`config.json` 原子写 |
| `ApiClient.java` | `Core/Ai/ApiClient.cs` | openai-chat / anthropic-messages / openai-responses、抖音 AI SSE（两阶段压缩、`StripUid`）、SSE 解析 |
| `AutoReply.java` | `Core/Ai/AutoReply.cs` | 触发规则（私聊 / 群 @ / 命令）、指令、黑白名单、管理员、`[fd]`、蓝字、引用、降级重发、DSH 收件箱分支；**改为 `HandleBatchAsync` 由 PollService 驱动** |
| `LocalApi.java` | `Core/LocalApi/LocalHttpServer.cs` + `Inbox.cs` | TcpListener 手写 HTTP/1.1，全部路由 + `X-DouIM-Key` + 长轮询 `/inbox` |
| `LogStore.java` | `Core/LogStore.cs` | 内存环形 + 按天文件，不含凭据 |
| `MainActivity.fmtDay` 等 | `Core/Profile/UidEra.FmtDay/FmtTime` | 时间格式化 |
| `LoginActivity.grabToken` | `Core/Auth/ImTokenHelper.cs` + `Views/LoginView.xaml.cs` | JS 注入脚本逐句移植（四级兜底），改写到 `window.__douimGrab` 后轮询读取，避免 Promise 返回值不确定 |
| `CookieStore`（散在 AppState/LoginFlows） | `Core/Auth/CookieStore.cs` | Cookie 规范化、sessionid 判断 |
| `douyin-web-reverse` 签名式 1 | `Core/Protocol/WebSign.cs` | `x-secsdk-web-signature` 备用补签 |
| `PageChats/PageHome/PageSend/PageSettings/PageLog/PageApi/ConvInfo/LoginActivity` | `App/Views/*` + `MainWindow` + `PollService` | 行为参考（列表、气泡、引用、悄悄看、资料卡、发包、设置、日志、登录）；UI 全新 WPF 实现，不用 MVVM 框架 |

## 2. 关键行为对照

### 2.1 轮询（重要差异：单循环）

原版：`KeepAliveService` 持有唯一 `ImClient` 并在引擎线程里跑全局流；UI 的 ticker 读 `Inbox` 或 301 拉当前会话（工作区/后台任务）。
本工程：`Services/PollService.cs` 是**唯一**循环，每轮：

1. `FetchAllMessagesAsync(0)`（cmd 12048）→ 回传 `OnMessages` 落盘 + 刷新 UI；若 AI 开启且引擎运行 → `engine.HandleBatchAsync(msgs)`；
2. 每 6 轮（或手动刷新）`ListConversationsAsync()`（cmd 2006）→ 合并、保存快照、刷新列表；
3. 节拍：AI 运行 → `IsHot ? 700 : 2500`；否则 `窗口活跃 ? PollActiveMs(2000) : PollIdleMs(4500)`。

避免两个游标消费者互抢消息（否则 AI 引擎会漏消息）。`AutoReply` 只保留处理逻辑（`Start/Stop/HandleBatchAsync/IsHot`），不再自己起线程。

### 2.2 防撤回

- `ImClient` 解析每条消息（301 / 12048 / 211）后调用 `Archive.ApplyKeep(msg)`：原文第一次出现即写 `orig.jsonl`（只留第一次，撤回空壳不会覆盖）；遇到 `{"recalled":true}` / `recall_content` / `Recall Content Hided` 等空壳用原文表顶回 `RawKeep`。
- `Msg.EffectiveContent`：撤回时返回 `RawKeep`，否则 `Content`；气泡渲染、卡片解析、JSON 查看、AI 上下文、LocalApi `/history` 都用它。
- 启动时 `Archive.Init` 加载原文表；`LoadMessages` 逐条再 `ApplyKeep` 兜底。
- 撤回后仍显示原文是「下次拉取/轮询拿到撤回空壳时」生效（本地先有的原文不会被覆盖）。

### 2.3 资料卡

- 私聊：昵称、uid、IP 归属地（`ip_location_v2` → `ip_location` → `store_region` 中文）、抖音号、注册时间（`UidEra.Best(uid, shortId, peer.RegisterTime)`，先本地算再异步覆盖）、加好友时间（`cv.CreateTime`）、未读数（2030）、sec_uid、conversation_id、本地消息数。
- 群聊：群昵称、conversation_id、short_id、sec_uid、群主（ownerUid + 昵称表）、群创建时间（2006 field 50.18）、成员数、未读数、在线状态（605 的 `online_status>0` 计数）、成员列表（uid / 昵称 / role / 在线 / 群主标记）、本地消息数。

### 2.4 「悄悄看」

原版是多个入口（以图换图、交换位置、默契问答、仅看一次、卡片 JSON）。本工程统一到 `JsonPeekWindow`：

- 原始 JSON 美化显示（可复制）；
- 卡片解析（类型 / 标题 / 作者）；
- `skey`、origin/large/thumb、img 直链；
- 位置卡片 `lat/lng` 正则提取；
- 问答类字段（`question/quiz/answer/默契`）与「仅看一次」类字段（`once/read_once/burn/仅看一次`）检测提示——原文总在本地；
- 已撤回消息标注「本地防撤回保留原文」；
- 「打开图片（自动解密）」：`MediaCache.ResolveAsync`（origin→large→thumb，AES-256-GCM，缓存）→ `ImageViewerWindow`。
- 仅看一次的图片/消息：首次读到即写入 `archive/messages/*.jsonl`，之后一直可回看。

### 2.5 发数据包

`PacketView`：`CmbPreset` 第 0 项为「手写 JSON」，其余 43 项对应 `Cards.Presets[0..42]`；选中后填提示/示例/备注，参数 1/2 + 消息框 + 引用（serverMsgId + 摘要）→ `FromPreset` 生成 content → 预览 → 发送。类型判定：预设用 `Card.MessageType`；手写模式用 `msg_type` 框或 `Packet.PickMsgType(content)`。

### 2.6 AI 代聊

- 触发：私聊全部；群聊仅 @ 我（`GroupAtOnly=true`）；白名单为空=全部，否则按 conversationId 或对方 uid 匹配；黑名单整会话跳过；系统通知（msg_type=1）与撤回空壳跳过；表情在私聊转成「（发了一个表情）」，群聊非 @ 忽略；卡片消息用摘要文本进上下文。
- 命令仅自己/管理员可触发：`/id`、`/发包`、`/blackadd`、`/rmblack`、`/取信息 [n]`（取触发消息往上第 n 条原文 JSON 发回）。
- 生成：`Prompts.BuildSystem`（人设 + 协议段 + `[fd]` 开关说明）；上下文取 `Archive.LoadMessages` 最近 `ContextSize` 条，格式 `名字(uid) HH:mm: 文本`，尾部 `对方说：\n<当前句>`。
- 输出：按 `[fd]` 拆分（默认关，关了会把字面 `[fd]` 替换为空格）；每个分段按行扫描 `[[card:类型]]{JSON}`：`web` → 文本卡、`at` → `AtCard`、数字 → 该 msg_type、其它当文本；普通文本在 `BlueReply` 开时套 `AtCard(text, 触发者uid, convId)`；失败按「蓝字+引用 → 纯文字+引用 → 蓝字无引用 → 纯文字无引用」降级。
- 后端：`douyin` → `ApiClient.ChatAsync` wire=`douyin-search`（两阶段压缩，只用人设，不塞协议段）；`openai` → 三条 wire 之一；`dsh` → 不调用模型，消息进 `Inbox`，由外部插件经 LocalApi `/inbox` + `/send` 回复。

## 3. 未移植 / 简化（详见 KNOWN_ISSUES.md）

- 未移植：Bubble 气泡装扮、Heat 群聊节律统计（`/heat` 返回固定形状 + `supported:false`）、多渠道登录（WorkBuddy / TRAE / 端砚 / 超级麦吉 / SSO 一键登录）、Android 专属能力（通知监听、悬浮球、保活）、勋章/标记已读上报（2018）、`/算命` `/cai` `/new` 等扩展指令、`set_chat_block` / 取关 等非 IM 写接口、视频发送的 UI 入口（LocalApi `/sendmedia` 支持）。
- 简化：AutoReply 引擎节拍合并进 PollService；自动引用默认关、通过 `hint` 正确携带；LocalApi `/inbox` 无「取走锁」（读即取走语义，`/release` 仅唤醒）；消息上限每会话 4000 条；UI 一次渲染最近 400 条。

## 4. 工程与构建注意

- `global.json` 固定 SDK `9.0.321`。当前机器未安装 8.0 SDK，但装有 8.0 运行时/目标包；SDK 9 可直接构建 `net8.0` 与 `net8.0-windows`（已验证：`dotnet build DouIM.Desktop.sln -c Release` 0 error / 0 warning）。
- `DouIM.App.csproj` 开启 `UseWPF` + `UseWindowsForms`（仅托盘 `NotifyIcon` 与 `SystemIcons` 用 WinForms），并通过 `<Using Remove="System.Windows.Forms" />`、`<Using Remove="System.Drawing" />` 去掉 WinForms 隐式 using，避免类型二义。
- 唯一 NuGet 依赖：`Microsoft.Web.WebView2 1.0.4443.33`（登录用）。其余全部用 BCL（`HttpClient`、`System.Text.Json`、`AesGcm`、`TcpListener`）。
- 测试未引入 xunit / NUnit，`DouIM.Tests` 是控制台断言运行器（离线可跑，亦承载 `--selftest`）。
- 发布：`dotnet publish src/DouIM.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish`。
