# 协议参考（DouIM Desktop 实现口径）

> 字段号 / cmd 号 / 结构全部来自原版 `refs/douim/app/src/com/douyin/im/*.java`。括号内标注的是本工程 C# 对应实现位置与原版行号范围，便于逐项核对。

## 1. IM 通道

- 主机：`https://imapi.douyin.com`，方法 `POST`，body 为 **protobuf**（`Content-Type: application/x-protobuf;`，`Accept: application/x-protobuf`）。
- 鉴权：cookie 整串（`www.douyin.com`，含 `sessionid`）+ 信封 field 4 的 `token`（页面抓的 im token，兜底 `sessionid` 本身，32 位）。
- 没有实时推送：网页端不建 frontier / bytelink 订阅，只能轮询（增量 cmd **12048**）。
- 请求头：桌面 Chrome UA、`Referer: https://www.douyin.com/`、`Origin: https://www.douyin.com`、`Cookie`。代码在 `Core/Protocol/ImClient.cs:PostAsync` 统一组装，并带全局 400ms 节流闸门（`paceRequest` ↔ 原版 ImClient.java:163-191）。

## 2. 请求信封（`BuildRequest`，原版 ImClient.java:97-117）

| field | 值 | 含义 |
|---|---|---|
| 1 | cmd | 命令号（varint） |
| 2 | sequence_id | 自增（`Interlocked.Increment`） |
| 3 | `"1.0.0"` | sdk_version |
| 4 | token | 会话 token（空则不写） |
| 5 | 3 | Refer.PC |
| 6 | inbox_type | 默认 1；全局流用 0（`MsgInbox`） |
| 7 | `"douyin_pc"` | build |
| 8 | body 子消息 | 见下「双层包装」 |
| 9 | deviceId = **uid** | 原版把 uid 当 deviceId |
| 10 | `"channel_pc_web"` | |
| 11 | `"douyin_pc"` | |
| 12 | `"web"` | |
| 13 | `"Windows 10"` | |
| 14 | `"1.0.0"` | |
| 18 | 1 | auth_type = SESSION_AUTH |
| 21 | `"douyin_web"` | |
| 22 | `"web_sdk"` | |

**双层包装**：`envelope(field8 = RequestBody)`，`RequestBody` 里再包一层与 cmd 同号的字段，例如：

- 发消息 100：`RequestBody.field 100 = SendMessageRequestBody`
- 会话列表 2006：`RequestBody.field 2006 = GetUserConversationListRequestBody`
- 增量 12048：`RequestBody.field 12048 = {1: version, 4: read_version}`
- 历史 301：`RequestBody.field 301 = {1: convId, 2: convType, 3: shortId, 4: direction, 5: anchor?, 6: limit}`

漏掉里层包装会得到 `status_code=4 / invalid request`（douyin-web-reverse 实测）。

**响应信封**（`ParseEnvelope`）：field 1 cmd、3 status_code、4 error_desc、7 logid、**6 = 业务 ResponseBody**。业务字段就在 ResponseBody 里以 cmd 号为号（如 `ResponseBody.2006`、`ResponseBody.12048`、`ResponseBody.100`）。

## 3. cmd 速查

| cmd | path | 用途 | 请求 / 响应要点 | C# |
|---|---|---|---|---|
| 100 | `v1/message/send` | 发消息 | `body.sub(100, SendMessageRequestBody)`；响应 `100 → 1 serverMsgId / 3 status / 4 clientMsgId / 5 checkCode / 6 checkMessage` | `SendMessageAsync` |
| 702 | `v1/message/recall` | 撤回自己的消息 | `body.sub(702, {1 convId, 2 shortId, 3 convType, 4 serverMsgId})`；必须同时带 1+2+3+4 且包一层 oneof | `RecallMessageAsync` |
| 200 | `v1/message/get_by_user` | 首屏全量 / 游标历史 | 在 `v3/message/get_user_message` 上是 50 字节空壳，不要用 | — |
| 12048 | `v3/message/get_user_message` | **增量同步核心** | 见 §5 | `FetchAllMessagesAsync` |
| 301 | `v1/message/get_by_conversation` | 单会话历史 | `4=1` OLDER 翻历史（配 `5=anchor_index`）；`4=3` FROM_LATEST 取最近 | `FetchHistoryAsync` / `FetchMessagesAsync` |
| 310 | `v1/message/get_from_conversation_by_time` | 按时间翻页 | field 1 是 short_id 不是 cid（未使用） | — |
| 2006 | `v1/conversation/list` | 会话列表 | `1=sort(4=ACTIVE_TIME,1=JOIN_TIME)`、`2=cursor(恒0)`、`3=conType(1单聊/2群聊)`、`4=limit(≤50)`、`8=with_cold(1)`；**limit>50 静默 0 条**；conType=0 只回单聊，必须分别拉 {1,2} | `ListConversationsAsync` |
| 901 | `v1/conversation/get_core_info` | 会话核心信息 | **已空壳**；群名/群主/建群时间改从 2006 的 field 50 拿；仅保留 `/core` 诊断用 | `RawCoreInfoAsync` |
| 2015 | `v1/profile/get_info` | 头像 | `{1 uid, 2 1}` → `2015 → 1 profile → 2/3 url` | `FetchAvatarUrlAsync` |
| 2030 | `v1/client/unread_count` | 未读数 | `{2 convType, 3 shortId, 5 convId}` → `2030 → 1 conv_unread → 1 badge_count` | `FetchUnreadAsync` |
| 2005 | `v1/conversation/get_ticket` | 会话 ticket | `{1:1, 2 convType, 3 convId, 5 shortId}` → `2005 → 1 ticket`；本地缓存 120s | `GetTicketAsync` |
| 609 | `v2/conversation/create` | 建会话 | `{1:1, 2 toUserId, 3:1, 4:idempotent_id}` → `609 → 1 conversation → fields 1..4/50` | `CreateConversationAsync` |
| 605 | `v1/conversation/participants_list` | 群成员 | `{1 convId, 2 shortId, 3 convType, 4:0, 5 limit}` → `605 → 1 page → repeated 1 Participant{1 uid, 3 role, 4 alias, 5 sec_uid, 30 online_status, 40 avatar_url}`；**没有 join_time** | `FetchMembersAsync` |
| 652 | `v1/conversation/leave` | 退群 | `{1 convId, 2 shortId, 3 convType}` | `LeaveConversationAsync` |
| 211 | `v1/message/get_message_by_server_id` | 按 server id 取单条（引用原文） | `{2 convType, 3 shortId, 4 convId, 5 serverMessageId}`；响应形状 A/B/C/D 都尝试解 | `FetchRefTextAsync` |

## 4. 核心结构

### MessageBody（消息对象，`ImClient.MsgFromFields`）

`1 conversation_id`、`2 conversation_type`、`3 server_message_id`、`4 index_in_conversation`、`5 conversation_short_id`、`6 message_type`、`7 sender`、`8 content`、`9 ext map`（重复项；`15 property_list` 也可能带同样结构）、`10 create_time`、`12 status`、`18 reference_info`。

ext 里关心的键：`a:chat_bubble`（气泡）、`s:mentioned_users` / `a:mentioned_users` / `s:mention_users`（@ 名单）。

### SendMessageRequestBody（`BuildSendBody`）

- `1 conversation_id`、`2 conversation_type`、`3 short_id`（非 0 才写）、`4 content`（JSON 字符串）
- `5` ext map **五件套**：`s:client_message_id`、`s:stime`（毫秒）、`s:mentioned_users`（空串）、`a:enter_method=click_message`、`a:im_client_send_msg_time`（毫秒）
- `6 message_type`（7=文本、2/27=图片、5=表情、8=视频卡、25=用户名片、21=直播、22=音乐、77=图集、150=文件、502=位置 等）
- `7 ticket`、`8 client_message_id`（uuid 去横线 32 位）
- `11 ref_msg_info`：`1 referenced_message_id`、`2 hint`（**RefMsgHint JSON 必填**：`{"version":1,"refmsg_type":7,"nickname":..,"content":..(≤60 字),"refmsg_uid":..,"refmsg_sec_uid":..}`；只给 id 不给 hint 时服务端 status=0 但静默丢掉引用）

成功判据：`http 2xx && envelope.status_code==0 && 100.status==0`；`checkCode=2` 是服务端拒收（常见于风控 8610、蓝字卡+引用、缺失 con_id）。

### ConversationInfoV2（2006 响应，`ParseConv`）

`1 conversation_id`、`2 short_id`、`3 type`、`4 ticket`、`7 members`、`9 inbox_type`、`10 badge`、`20 user_info{1 uid, 5 sec_uid}`、`6 first_page_participants`、`50 ConversationCoreInfo{5 name, 7 icon, 12 owner_uid, 18 create_time}`、`54 security_conversation_id`、`80 repeated MessageBody`（取 `10 create_time` / `8 content` / `7 sender` 作为 lastTime/lastText/lastFromMe）。

- 群创建时间 = field 50 的 18；群主 = field 50 的 12；单聊 create_time = 加好友/首次私信时间。
- 单聊对方 uid 先从 `0:1:<uidA>:<uidB>` 解析（排除自己），`user_info.1` / 参与者兜底。

### 12048 增量同步（`FetchAllMessagesAsync`）

- 请求：`body.sub(12048, {1: syncVersion, 4: readVersion})`，信封 `inbox=0`。
- 响应：`ResponseBody.12048 → field 1 GetRecentMessageRespBody`：
  - `1 next_conversation_version`
  - `2 repeated ConversationRecentMessage {5 conversation_id, 11 conversation_type, 1 short_id, 2 repeated MessageBody}`
  - `3 has_more`
  - 外层 `field 4 = ConversationReadInfoRespBody → 3 next_read_version`
- 首次 `version=1` 会把全部历史按版本分页吐出；`has_more=1` 时游标也要推进。每轮最多翻 3 批（`probe` 时 1 批）。
- 无新消息时约 151 字节、has_more=0、0 个会话。
- 游标（syncVersion / readVersion）由 App 落盘到 `config.json.Cursors`。
- `firstScreenDone`、`SyncMore`、`EmptyRounds` 状态用于诊断。

## 5. 图片解密（`Core/Media/ImgDec.cs` ↔ ImgDec.java）

- AES-256-GCM：`key = hex(skey)`（64 hex = 32 字节），**IV = 密文前 12 字节**，tag = 末尾 16 字节，待解密 = `密文[12..^16]`（.NET `AesGcm(key, 16)`）。
- `skey` 不是偶长度 hex / 长度不足 → **原样返回**（网页端 `if (!o) return r`）。
- 标签校验失败 → 返回 `null`（表示这把 skey 对不上这条密文）。
- origin / large / medium / thumb 四个尺寸各自独立加密（同 skey 不同 IV）；origin 是 HEIC，其余是 WebP。
- 加密图片的 `resource_url` 是 `EncryptUrlModel`：`oid`、`skey`、`origin_url_list`、`large_url_list`、`medium_url_list`、`thumb_url_list`（**裸字符串数组**，不是对象）。`MsgCard.FillEncrypted` 抠出 skey 与三档 URL，并把混进 `img` 的密文 URL 摘掉；`MediaCache.ResolveAsync` 按 origin → large → thumb 顺序下载、解密、按文件头认格式并缓存；HEIC 只作最后兜底（WPF 不原生解码，界面显示缓存路径）。
- `inline_pic` 是明文 WebP 的 base64（`data:image/webp;base64,...`），优先直接显示。
- CDN 下载：裸链不带 cookie，UA 必须桌面 Chrome，`Referer: https://www.douyin.com/`。

## 6. 媒体上传（`Core/Media/Uploader.cs` ↔ Uploader.java）

```
① GET  https://www.douyin.com/aweme/v1/web/im/upload/config/v2/?device_platform=webapp&aid=6383  → STS（取 public_image_config：access_key_id / secret_access_key / session_token / space_name / expire_at）
② GET  https://vod.bytedanceapi.com/?Action=ApplyUploadInner&...（AWS V4，service=vod，region=cn-north-1）
③ POST https://<UploadHost>/upload/v1/<StoreUri>   （注意是 POST 不是 PUT；Content-CRC32 必须 8 位小写 hex）
④ POST https://vod.bytedanceapi.com/?Action=CommitUploadInner&...（EncryptionMode/EncryptionKey 放 query）
⑤ cmd 100 v1/message/send（content 里带 uri/skey/md5）
```

- AWS V4 与标准 S3 的差异：SignedHeaders 用分号 `host;x-amz-date;x-amz-security-token`；service=vod；只签 host / x-amz-date / x-amz-security-token 三个头；canonical query 按 key 排序 + RFC3986 编码。
- Apply 返回两种结构：image/object → `Result.UploadAddress.{StoreInfos[0].StoreUri/Auth, UploadHosts[0], SessionKey}`；video → `Result.InnerUploadAddress.UploadNodes[0].{...UploadHost, Vid}`。
- `Functions`（Commit 的 body 里）：image → `policy-set: "check,thumb,medium,large"`；gif → `still 480x480`；video → `medium` + `aes_chunk_size 524288`。
- 文件也走 `FileType=image` + `public_image_config`（object 通道 `aweme_im_files` 拿不到 skey）。
- 发送 content（LocalApi `/sendmedia` 与聊天页「图片」按钮一致）：
  - 图片：`msg_type=27, aweType=2702`（gif 2703）：`{"aweType":2702,"resource_url":{"oid":uri,"skey":..,"md5":..,"data_size":明文长度},"md5":..,"from_gallery":1,"check_pics":[]}`
  - 文件：`msg_type=26, aweType=15001`：`{aweType, name, data_size, md5, skey, uri, format}`
  - 视频：`msg_type=15, aweType=10900`：`{aweType, video:{tkey:uri, md5, skey, vid, is_new_encrypt:1}, poster?:{oid,md5,skey}, width,height,duration,check_pics:[]}`

## 7. 资料查询（`Core/Profile/ProfileApi.cs` ↔ ProfileApi.java）

| 目标 | 接口 | 说明 |
|---|---|---|
| 本人注册时间 | `GET https://aweme.snssdk.com/privacy/info/query?catalog_id=101&catalog_type=REGISTER_TIME&aid=1128` | 返回 `data.register_time` 字符串；catalog_id 201=实名、100=手机号；**aid=1128 必带** |
| 他人资料/归属地（App） | `GET https://api3-core-c.amemv.com/aweme/v1/user/profile/other/?aid=1128&...&_rticket=<ms>&user_id=<uid>&sec_user_id=...` | `store_region`（如 `cn-yn`）、`ip_location`、`profile_info.ip_location_v2`、`avatar_larger.url_list[0]`、`register_time` |
| 他人资料/归属地（Web 兜底） | `GET https://www.douyin.com/aweme/v1/web/user/profile/other/?device_platform=webapp&aid=6383&...&sec_user_id=...&user_id=...` | `ip_location` 形如「IP属地：广东」，`CleanLoc` 去前缀 |
| 本人资料 | `GET https://www.douyin.com/aweme/v1/web/user/profile/self/?device_platform=webapp&aid=6383`（桌面 UA），失败再退 App 端 | 粘贴 Cookie 登录时取 uid / 昵称 / 抖音号 / 头像 |

- App 接口必须 **Android App UA**（`com.ss.android.ugc.aweme/300904 ... Cronet/TTNetVersion...`），桌面 Chrome UA 会 403；Web 端用桌面 Chrome UA。
- profile/other 限流很凶（约 8~10 次后空 body / status_code 8）→ **12 小时缓存**（内存 + `peer_cache.json`），空回包时用缓存补空字段。
- 注册时间推算（`UidEra`）：19 位 uid → `regSec = uid >> 32`（精确到秒，合理区间 2020-05~2030-03）；号段表给年代区间；short_id 桶只收窄上界。服务端 `register_time > 0` 时优先。
- 归属地代码 → 中文（`RegionName`）：`cn-bj`~`cn-xj` 省级映射。

## 8. 网页端读接口签名（`Core/Protocol/WebSign.cs`，备用）

```
tail = q + "&uifid=" + UIFID + "&timestamp=" + ts
sig  = hex(md5(UIFID + "_" + ts + "_" + C + "_" + tail))
C    = A96D855A08C0A9707F8BEF0D9A527E4E
URL  = host + path + "?" + tail + "&x-secsdk-web-signature=" + sig
头   = x-secsdk-csrf-token: DOWNGRADE
```

只适用于 `www.douyin.com/aweme/v1/web/*` 读接口；**不适用搜索**（带签名返回 2483）。原版 Java 读接口不签名也能通，本类做补签备用（离线单测验证公式）。

## 9. AI 后端（`Core/Ai/ApiClient.cs` ↔ ApiClient.java）

- `openai-chat`：`POST {base}/chat/completions`，`Authorization: Bearer <key>`；回包 `choices[0].message.content`。
- `anthropic-messages`：`POST {base}/messages`，头 `x-api-key` + `anthropic-version: 2023-06-01`；回包 `content[].text`（只取 type=text）。
- `openai-responses`：`POST {base}/responses`；回包 `output_text` 或 `output[].content[].text`。
- 若上游返回 SSE（`data:` 行），`ExtractStream` 兼容 openai `delta.content`、anthropic `delta.text/content`、responses `delta` 字符串与 `response.output`。
- **抖音 AI 反代**：`GET https://so.douyin.com/aweme/v2/search/ai/stream/?keyword=<urlenc>&aid=581610&version_code=32.1.0&ai_page_type=ai_chat&search_channel=aweme_ai_chat&search_source=ai_default_search_keyword&count=5&cursor=0&offset=0&token=search&device_id=7712821478274369087&need_integration_card=1&enable_ai_tab_new_framework=1&pc_ai_search_enable_rich_media=1&enable_multiple_chat_msite=1`；SSE 正文在每帧 `data[].display.display.generation_spans[].text.content`；输出层 `StripUid` 去掉 8 位以上纯数字（防引用长 id 被复述）。两阶段：历史 ≥50 字先压成 50 字摘要，再带人设+摘要+对方这句要回复。
- 系统提示词（`Prompts.cs`）：协议段改编自原版 `DEFAULT_PROMPT_ALL`（直接开口回复、不用 markdown、`[[card:类型]]{JSON}` 卡片行、`[[card:at]]{"uid","text"}`、常用类型清单、`[fd]` 说明）。

## 10. 轮询节奏与风控

- 全局流 cmd 12048 只由 `PollService` 单循环消费：
  - 未开 AI：窗口活跃 `PollActiveMs=2000ms` / 静默 `PollIdleMs=4500ms`（关掉智能限速时可按设置调小）；
  - AI 运行：busy `700ms`（最近 60s 内有人说话）/ idle `2500ms`；
  - 会话列表 2006：启动第 1 轮 + 每 6 轮 + 手动刷新。
- 全局请求闸门：`ReqGapMs=400ms`（`SlowPoll=true` 时生效；关掉则不限速）。不做并发提速。
- 8610：`{"status_code":8610,"tips":"","status_msg":{...},"raw_check_code":2}` → 发消息被风控；不影响其它功能、不会封号；建议关闭代聊、养号一天。
- 403 会吊销整条会话（web-reverse 记录）→ 写操作不做探测。
- 2006 超过 50 → 0 条；搜索带签名 → 2483。

## 11. LocalApi（`Core/LocalApi/LocalHttpServer.cs` ↔ LocalApi.java）

- 只绑 `127.0.0.1`，端口从配置（默认 8791）向上探 20 个；`X-DouIM-Key` 为每实例随机 32 hex，存 `config.json.LocalKey`。
- `/handshake`：不校验 key，返回 `{ok, key, port, name:"douim", version, pa?}`。
- 端点与响应字段与原版对齐（`/status` `/convs` `/msgs` `/history` `/find` `/inbox` `/config` `/send` `/members` `/sendmedia` `/conv` `/core` `/log` `/net` `/dshlog` `/black_add` `/black_rm` `/take` `/release` `/port_hint` `/dsh_ready` `/ping` `/heat`）。uid / msgId / from 一律字符串，避免 JS 19 位精度丢失。
- `/inbox`：`wait=1` 时服务端最多挂起 `waitMs`（默认 25000ms）等新消息；AI 未开启返回空数组。DSH 模式读取即视为取走；外部 API / 抖音模式只读（`appReply=true`，避免插件抢答）。
- `/config`：GET 返回提示词/开关/后端/端口等；POST 局部更新（useDsh / promptAll / port / admins / whitelist / blacklist / groupAtOnly / contextSize / apiBase / apiKey / apiModel / apiWire）。
- `/send`：body `{conv?, content?, type?, text?}`；text → 文本卡；无 type 用 `Packet.PickMsgType`；蓝字卡在 `BlueReply=false` 时降级为普通文本；引用字段按原版（m03698）忽略。
- `/sendmedia`：`{conv?, kind:"image|file|video", name, data(base64), poster?(base64)}`，上传后按上表 content 发送。
