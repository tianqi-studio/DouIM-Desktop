# DouIM Desktop（C# / .NET 8 / WPF）

Windows 桌面版「抖音私信第三方客户端」——按 [xqe-bkflda/douim](https://github.com/xqe-bkflda/douim)（Android 原版，MIT）与 [xqe-bkflda/douyin-web-reverse](https://github.com/xqe-bkflda/douyin-web-reverse)（网页端协议研究）移植的 C# / WPF 实现。

> 仅供学习研究。属于第三方协议逆向类软件，可能违反抖音用户协议并带来账号风控风险；「悄悄看」「资料查询」等功能涉及他人隐私，请勿用于未经同意的对象或公开传播。使用后果由使用者自行承担。

## 下载

- GitHub Releases：<https://github.com/tianqi-studio/DouIM-Desktop/releases> → `DouIM.Desktop.exe`（win-x64 自包含单文件，约 147 MB，免安装 .NET）
- 也可按第 3 节自行构建；SHA256 与本次构建见对应 Release 说明

---

## 1. 交付内容

| 路径 | 说明 |
|---|---|
| `DouIM.Desktop.sln` | 解决方案（Core + App + Tests） |
| `src/DouIM.Core/` | 协议 / 登录凭据 / 媒体上传与图片解密 / 资料 / 卡片模板 / 存档 / AI 代聊 / LocalApi（无 UI 依赖） |
| `src/DouIM.App/` | WPF 桌面端（登录、会话与聊天、发包、AI 代聊、日志、设置、资料卡、悄悄看、全屏看图、托盘通知） |
| `src/DouIM.Tests/` | 离线单元测试 + 命令行协议自检（`--selftest`） |
| `publish/DouIM.Desktop.exe` | 构建后的自包含单文件 exe（win-x64，约 147 MB，双击即跑；不入库，见 Releases 资产） |
| `docs/PROTOCOL.md` | 协议细节（字段号 / cmd / 信封 / 结构 / 来源对照原版行号） |
| `docs/PORTING.md` | 原版 Java → C# 的移植对照与差异说明 |
| `PROGRESS.md` | 分层进度与验证状态 |
| `KNOWN_ISSUES.md` | **哪些验证过 / 哪些没验证 / 已知缺口**（请先读） |
| `DECISIONS.md` | 歧义取舍记录 |
| `refs/` | 两个参考仓库的只读克隆（仅本地参考，不入库） |
| `LICENSE-douim-MIT.txt` | 原版 MIT 许可证与服务声明 |

代码规模：约 1.2 万行（Core 约 7800 行，App 约 3700 行，Tests 约 670 行）。

---

## 2. 环境要求

- Windows 10 / 11 x64（开发与发布目标：Windows 11 x64）
- 运行：自包含 exe 不需要预装 .NET；若用 `dotnet run` 需 .NET 8 运行时
- 登录：WebView2 Runtime（Win11 自带；缺失时程序会提示，可改用「粘贴 Cookie」登录）
- 构建：.NET SDK 9.0.321（`global.json` 已固定；当前机器没有 8.0 SDK，用 SDK 9 构建 `net8.0` / `net8.0-windows` 目标，见 DECISIONS.md）。NuGet 需能访问 `api.nuget.org` 还原 `Microsoft.Web.WebView2 1.0.4443.33`。

> 已安装的旧/预览 SDK 不影响：`global.json` 把工作区固定在 `9.0.321`。

## 3. 构建 / 测试 / 发布

```powershell
# 构建（0 error / 0 warning）
dotnet build DouIM.Desktop.sln -c Release

# 离线单元测试（291 项断言：Pb、信封、ImgDec、UidEra、Cards、MsgCard、ApiClient、Archive、Config、LocalApi、ConvEnricher、撤回空条、8610 风控、防撤回真实性、AI 思考强度）
dotnet run --project src/DouIM.Tests -c Release

# 发布自包含单文件 exe（输出 publish\DouIM.Desktop.exe）
dotnet publish src/DouIM.App -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## 4. 运行与登录

双击 `publish\DouIM.Desktop.exe`（或 `dotnet run --project src/DouIM.App`）。

1. **扫码登录（推荐）**：左侧 WebView2 打开 `https://www.douyin.com`，用抖音 App 扫码登录网页版；页面出现抖音首页后点 **「读取 Cookie 并登录」**。程序通过 `CoreWebView2.CookieManager.GetCookiesAsync` 读取整串 Cookie（含 HttpOnly 的 `sessionid`），并在页面上下文里按原版四级兜底抓取 `token` 与 `uid`（模块 199927 → 模块 599090 `v_` → ImSdk 缓存 → `sessionid`）。
2. **粘贴 Cookie（兜底）**：右侧粘贴 `www.douyin.com` 的整串 Cookie（至少含 `sessionid`），需要时填数字 `uid`，点 **「用粘贴的 Cookie 登录」**。
3. 登录后进入会话页：左边会话列表（头像 / 昵称 / 最后一条 / 时间 / 未读），右边聊天区；点顶部导航切换 发包 / AI 代聊 / 日志 / 设置。

### 数据目录

`%APPDATA%\DouIMDesktop\`（可用环境变量 `DOUIM_DATA_DIR` 覆盖，便于测试）：

```
config.json                  配置（含 cookie / token，请勿外传）
archive/messages/*.jsonl     每条会话的消息缓存（JSONL，一行一条）
archive/orig.jsonl           防撤回原文表（key = convId:msgId）
archive/convs.json           会话快照（服务端不再返回的会话会作为「本地存档」挂回列表）
archive/names.json           uid → 昵称
archive/peer_cache.json      资料/归属地缓存（12 小时）
cache/                       图片缓存（解密后的 WebP/JPG/PNG/HEIC）
logs/douim-yyyyMMdd.log      按天日志（不记录 cookie / token / 请求体）
webview2/                    WebView2 用户数据目录
```

## 5. 功能一览

| 模块 | 内容 |
|---|---|
| 登录与会话 | WebView2 扫码 / 粘贴 Cookie；会话列表（2006，单聊+群聊分别拉取，每类最多 50 条）；隐藏/黑名单过滤；本地存档会话挂回 |
| 消息 | 历史（301，FROM_LATEST / OLDER 翻页）、增量轮询（12048）、气泡渲染（文本 / 图片 / 卡片摘要 / 引用 / 已撤回标记）、自动刷新、乐观追加 |
| 发送 | 文本、引用回复（`ref_msg_info` + 必填 `hint`）、蓝字 @（`[[at:uid]]` → `richTextInfos` infoType=1）、图片上传发送（Uploader：STS → ApplyUploadInner → 上传 → CommitUploadInner → msg_type 27/2702/2703） |
| 防撤回 | 每条消息第一次读到即落盘原文（`orig.jsonl`）；撤回空壳用原文顶回；重启后仍在（`Archive.LoadMessages` 会重新 ApplyKeep）；手动撤回自己的消息（702） |
| 悄悄看 | 选中/最后一条消息的原始 JSON 与解析：已撤回原文、卡片解析、**位置卡片 lat/lng**、问答/仅看一次字段提示、**以图换图原图**（skey + origin→large→thumb 解密链，AES-256-GCM）；全屏看图（缩放） |
| 资料查询 | 资料卡：加好友时间（会话 create_time）、注册时间（服务端 register_time 优先，否则 uid 推算：19 位 `uid>>32` 精确到秒 / 号段 ±3 年 / short_id 上界）、群创建时间与群主（2006 field 50）、IP 归属地（App profile/other → Web 兜底 → 12h 缓存）、抖音号、头像、未读数（2030）、群成员与在线状态（605） |
| AI 代聊 | 三种后端：抖音 AI 反代（so.douyin.com SSE 两阶段、免登录）/ 任意 OpenAI 兼容 API（openai-chat、anthropic-messages、openai-responses；支持设置**思考强度 off / low / high / max**，按 wire 映射 reasoning_effort / reasoning.effort / output_config.effort，模型不支持时自动去参重试）/ 本机 DSH（走 LocalApi）；智能限速（全局 400ms 闸门 + busy 700ms / idle 2500ms）、`[fd]` 分段、蓝字回复、自动引用、白名单/黑名单/管理员/隐藏会话；指令 `/id` `/发包` `/blackadd` `/rmblack` `/取信息 [n]` |
| 发数据包 | 43 种预置卡片（照搬 Cards.PRESETS：文本/蓝字艾特/网页卡/用户名片/直播/音乐/评论/视频/图集/图片/故事/POI/榜单/话题/优惠券/商品/橱窗/小程序/OneCard/群邀请/短剧/合集/收藏夹/贴纸/表情资源/密友/长视频/合并转发/第三方网页/平台卡/企业卡/动态容器/文件/位置/红包/表情）+ 手写 JSON 模式；引用回复；msg_type 自动推断 |
| 其他 | 图片 AES-256-GCM 解密（IV=前 12 字节，skey 非 hex 原样返回，HEIC/WebP 识别）、多轮询合一（全局流单消费者）、日志页、设置页、托盘图标 + 新消息气泡通知（可静音）、LocalApi 127.0.0.1:8791 |

## 6. 命令行协议自检（读 cookie → 2006 打印会话）

```powershell
# 方式 A：直接传 cookie 串
dotnet run --project src/DouIM.Tests -c Release -- --selftest --cookie "sessionid=...; ttwid=...; ..." --uid 123456789

# 方式 B：cookie 放文件
dotnet run --project src/DouIM.Tests -c Release -- --selftest --cookie-file cookie.txt
```

省略 `--uid` 时会先调 `profile/self` 取 uid。自检只发 2006/2015 等读请求，不写任何数据；诊断输出不含凭据。

## 7. LocalApi（127.0.0.1:8791）

只绑 `127.0.0.1`；端口被占自动往上探 20 个；每个实例随机生成 `X-DouIM-Key`。`GET /handshake` 不校验 key（把 key 交给本机插件），其余请求必须带 `X-DouIM-Key`。

端点：`/handshake` `/dsh_ready` `/port_hint` `/ping` `/status` `/convs` `/msgs` `/history` `/find` `/net` `/dshlog` `/log` `/inbox` `/take` `/release` `/black_add` `/black_rm` `/conv` `/core` `/heat` `/config` `/send` `/members` `/sendmedia`。
说明与与原版差异见 `docs/PORTING.md`；`/heat` 仅保留接口形状。

## 8. 来源与声明

- 协议与行为来源：[xqe-bkflda/douim](https://github.com/xqe-bkflda/douim)（Copyright (c) 2026 xqe-bkflda，MIT，见 `LICENSE-douim-MIT.txt`）
- 网页端签名/协议研究：[xqe-bkflda/douyin-web-reverse](https://github.com/xqe-bkflda/douyin-web-reverse)
- 本工程为独立 C# 重写，未修改原版仓库；保留 MIT 署名与原仓库链接。
- 免责声明沿用原版：**仅供学习研究，使用本工具产生的任何后果由使用者自行承担。**
