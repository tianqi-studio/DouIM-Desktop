# PROGRESS

更新时间：2026-12-26

## 总状态

| 层 | 状态 | 说明 |
|---|---|---|
| 解决方案与构建 | ✅ 完成 | `dotnet build DouIM.Desktop.sln -c Release`：**0 error / 0 warning**（Debug 同样通过） |
| DouIM.Core | ✅ 完成 | 协议 / 凭据 / 媒体 / 资料 / 卡片 / 存档 / AI / LocalApi，约 7800 行 |
| DouIM.App | ✅ 完成（编译 + 无窗口实例化冒烟通过） | WPF，约 3700 行；**未做真实点击式 GUI 验收**，见 KNOWN_ISSUES |
| DouIM.Tests | ✅ 291 项离线断言全部通过 | `dotnet run --project src/DouIM.Tests -c Release` |
| 文档 | ✅ 完成 | README / PROTOCOL / PORTING / PROGRESS / KNOWN_ISSUES / DECISIONS |
| 发布 | ✅ 完成 | `publish/DouIM.Desktop.exe`（win-x64 自包含单文件，约 147 MB） |
| 真机联通（真实 cookie） | ⚠️ 未执行 | 需要你的抖音账号 Cookie；我没有代替你登录 |

## P0（登录 → 会话 → 历史 → 收发 → 防撤回）

| 项 | 实现 | 离线验证 | 真机验证 |
|---|---|---|---|
| WebView2 扫码登录 + CookieManager 读 HttpOnly sessionid + 页面抓 token/uid（四级兜底） | `Views/LoginView`、`Core/Auth/ImTokenHelper` | 脚本常量断言 ✅ | ❌ 未验证 |
| 粘贴 Cookie 登录（sessionid 兜底 token、profile/self 取 uid、手动 uid 输入框） | `Views/LoginView.OnPasteLogin` | Cookie 解析断言 ✅ | ❌ 未验证 |
| 会话列表 2006（conType 1/2、sort 4/1、inbox 1/0、limit 50、with_cold、field 50/80/20/6/54） | `ImClient.ListConversationsAsync` / `ParseConv` | 字段解析逻辑经代码核对；信封单测 ✅ | ❌ 未验证 |
| 历史 301（FROM_LATEST / OLDER + anchor_index，加载更早） | `FetchMessagesAsync` / `FetchHistoryAsync` | 信封/解析共享代码单测 ✅ | ❌ 未验证 |
| 增量轮询 12048（多批 has_more、sync/read 游标落盘、inbox=0） | `FetchAllMessagesAsync` + `PollService` | 请求结构经代码核对 | ❌ 未验证 |
| 发送文本（ext 五件套、ticket 2005、checkCode=2 换票重试） | `SendHelper` / `ChatsView.OnSend` | RefHint/信封单测 ✅ | ❌ 未验证 |
| 引用回复（ref_msg_info + 必填 hint，失败去引用降级） | `ChatsView` / `PacketView` / `SendHelper` | RefHint JSON 断言 ✅ | ❌ 未验证 |
| 蓝字 @（`[[at:uid]]` → AtCard / infoType=1 / con_id） | `ChatsView.BuildTextContent` | AtCard JSON 断言 ✅ | ❌ 未验证 |
| 图片上传发送（Uploader 四步 + msg_type 27） | `Uploader` / `ChatsView.OnSendImage` | CRC32/SHA256/RFC3986/预设 JSON 断言 ✅ | ❌ 未验证 |
| 气泡渲染（文本 / 图片 / 卡片 / 时间分隔 / 引用） | `ChatsView.BuildMessageElement` | UI 冒烟实例化 ✅ | ❌ 未交互验证 |
| 私聊昵称/头像补全（901 → 605 → profile/other → 2015 → Web profile → im/user/info；名称为纯数字不再裸显 uid） | `ConvEnricher`、`MainWindow.RunEnrichAsync`、`ChatsView.MaybeLoadAvatar`、`Conv.DisplayName` | 占位名/回退/JSON 解析/Needs 断言 ✅；UI 冒烟 SetConvs 后显示 `uid N` ✅ | ❌ 未用真实账号验证（见 KNOWN_ISSUES 第 12 条） |
| 撤回后不再出现多余「（空消息）」条（聊天区/未读/通知/AI 统一忽略空白通知条；原文被清空仍可凭 RawKeep 找回） | `Models.cs`（`Msg.Recalled`/`EffectiveContent`）、`MsgCard.IsBlankBubble`、`ChatsView.RenderAll`、`MainWindow.OnMessagesUi`、`AutoReply` | 撤回空条单测 ✅ | ❌ 未用真实账号验证 |
| 防撤回（首次读到落盘、空壳顶回原文、重启仍在） | `Archive.ApplyKeep` / `SaveMessages` / `LoadMessages` | Archive 单测 ✅（含撤回覆盖场景） | ❌ 未验证 |
| 图片 AES-256-GCM 解密 / 全屏看图 | `ImgDec` / `MediaCache` / `ImageViewerWindow` | GCM 往返 + 错误 key + 非 hex 透传单测 ✅ | ❌ 未用真实密文验证 |

## P1（资料 / 悄悄看）

| 项 | 实现 | 离线验证 | 真机验证 |
|---|---|---|---|
| 资料卡（加好友 / 注册 / 群创建 / 群主 / 归属地 / 在线 / 未读 / 抖音号） | `ProfileWindow`、`ProfileApi`、`UidEra` | UidEra 三把尺子断言 ✅；归属地映射 | ❌ 未验证 |
| 悄悄看（撤回原文 / 卡片 JSON / 位置坐标 / 问答 / 仅看一次 / 原图解密） | `JsonPeekWindow`、`MsgCard` | MsgCard 归类/加密链/AtMe 断言 ✅ | ❌ 未验证 |
| 消息列表 `@` 我判定（richTextInfos / mention_users / ext mentions） | `MsgCard.AtMe` / `MentionsMe` | 断言 ✅ | ❌ 未验证 |

## P2（AI 代聊）

| 项 | 实现 | 离线验证 | 真机验证 |
|---|---|---|---|
| 抖音 AI 反代（SSE 解析、两阶段压缩、去长数字） | `ApiClient` | SSE 解析/去数字断言 ✅ | ❌ 未联网调用 |
| OpenAI 兼容三条 wire（openai-chat / anthropic-messages / openai-responses） | `ApiClient` | 请求体/回包/SSE 解析断言 ✅ | ❌ 未联网调用 |
| 本机 DSH（Inbox + LocalApi `/inbox` `/send`） | `AutoReply`（dsh 分支）、`Inbox`、`LocalHttpServer` | LocalApi 端到端（本地回环）断言 ✅ | 需自备 DSH 插件 |
| 触发规则（私聊 / 群 @ / 管理员 / 白名单 / 黑名单 / 系统消息跳过 / 表情处理） | `AutoReply.HandleAsync` | 逻辑经代码核对 | ❌ 未验证 |
| 指令 `/id` `/发包` `/blackadd` `/rmblack` `/取信息 [n]` | `AutoReply.TryCommandAsync` | Packet 解析断言 ✅ | ❌ 未验证 |
| `[fd]` 分段、`[[card:xx]]` 卡片行、蓝字回复、自动引用、降级重发 | `AutoReply.SendReplyAsync` 等 | 逻辑经代码核对 | ❌ 未验证 |
| 节拍：busy 700 / idle 2500；智能限速全局 400ms | `PollService` / `ImClient` | 构造参数经代码核对 | ❌ 未验证 |

## P3（发包等）

| 项 | 实现 | 离线验证 | 真机验证 |
|---|---|---|---|
| 43 种预置卡片（Cards.PRESETS 全量移植）+ 手写 JSON | `Cards` / `PacketView` | **全部 43 个预设生成结果均为合法 JSON** ✅ | ❌ 未发送验证 |
| LocalApi 全部端点 + X-DouIM-Key + /handshake | `LocalHttpServer` | 本地回环端到端（401、handshake、config、convs、conv、find、net、log、black_add/rm、inbox、dsh_ready、take、heat、stop） ✅ | — |
| 设置页（端口 / key / 限速 / 缓存 / 清存档） | `SettingsView` | UI 冒烟 LoadFromConfig/UpdateStats ✅ | ❌ 未交互验证 |
| 日志页 | `LogsView` | 编译 + 冒烟 ✅ | ❌ 未交互验证 |
| 托盘 + 通知 | `MainWindow`（NotifyIcon） | 编译通过；**未在桌面实际显示** | ❌ 未验证 |
| 打包 exe | `publish/DouIM.Desktop.exe` | 发布命令成功、产物存在 | ❌ 未双击运行 |

## 测试明细

```
dotnet run --project src/DouIM.Tests -c Release
==== 结果: 291 通过, 0 失败 ====
```

- Pb：vint 0 省略、vintForce 0 保留、空串省略、map entry、子消息、>7bit varint
- 信封：22 个字段逐项、双层包装、sequence 递增、RefHint JSON、isRecalled、cleanName
- Cookie / Token 兜底 / 抓取脚本内容 / WebSign 公式
- UidEra：19 位秒级、16 位号段、11 位号段 + short_id 上界收窄、服务端真值优先
- ImgDec：GCM 往返、错 key → null、非 hex 透传、格式嗅探；Uploader：CRC32/SHA256/MD5/RFC3986
- Cards：文本/At/位置/视频等关键模板 + **43 个预设全量 JSON 合法性**；Packet 5 种；MsgCard 归类/加密链/inline_pic/AtMe/PlainText
- ApiClient：三类 SSE、三种回包、抖音 SSE、去长数字、三种请求体、系统提示词
- Archive / ConfigStore：防撤回覆盖、JSONL 去重、ghost 会话、持久化往返、名单
- LocalApi：真实 TCP 回环（随机空闲端口）跑通 20+ 路由与鉴权
- 防撤回真实性：`Msg.HasKeptOriginal`（有原文 vs 离线空壳的区分）、`ConvItem.BuildPreview` 撤回预览中文化
- 外部 AI 思考强度：三条 wire 的 off/low/high/max 请求体映射（含 Anthropic max_tokens 上调与基线无参数）、NormalizeThink、本地假 HTTP 服务验证「400 去参重试 → 记住不支持 → 后续直发」
- 8610 风控：`SendResult.IsRiskControlled` / `ExtractStatusCode`（CheckMessage 内 JSON、Raw、嵌套转义三种来源；普通 checkCode=2 与成功回包不误判）
- 撤回空条：`Msg.Recalled` 识别「content 被清空但 RawKeep 有原文」、`MsgCard.IsBlankBubble` 隐藏空白通知条（空/{}／[]／空白）、正常消息与含原文的撤回消息不误伤
- 私聊昵称/头像：`Conv.IsPlaceholderName`（空/纯数字/uid N）、`DisplayName` 回退持久化昵称表、`CleanName` 去 `[单聊]` 前缀、`ProfileApi.ParsePeerJson`（user 节点 + avatar_larger）、`ConvEnricher.Needs` 判定 + 存档会话不补

## 未完成 / 未验证

见 `KNOWN_ISSUES.md`（最重要的两条：**真实抖音接口未联通验证**、**GUI 未做交互式手工验收**）。
