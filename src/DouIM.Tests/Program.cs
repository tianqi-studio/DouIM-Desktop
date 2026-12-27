using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DouIM.Core;
using DouIM.Core.Ai;
using DouIM.Core.Auth;
using DouIM.Core.Cards;
using CardsLib = DouIM.Core.Cards.Cards;
using DouIM.Core.LocalApi;
using DouIM.Core.Media;
using DouIM.Core.Profile;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;

namespace DouIM.Tests;

/// <summary>
/// 离线单元测试 + 命令行协议自检。
///   DouIM.Tests.exe                 跑离线测试
///   DouIM.Tests.exe --selftest --cookie "sessionid=...; ..." [--uid 123]   读 cookie → 2006 打印会话
///   DouIM.Tests.exe --selftest --cookie-file path [--uid 123]
/// </summary>
internal static class Program
{
    private static int _pass;
    private static int _fail;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Any(a => a == "--selftest" || a == "selftest")) return await SelfTestAsync(args).ConfigureAwait(false);

        RunAll();
        Console.WriteLine();
        Console.WriteLine("==== 结果: " + _pass + " 通过, " + _fail + " 失败 ====");
        return _fail == 0 ? 0 : 1;
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { _pass++; Console.WriteLine("  [PASS] " + name); }
        else { _fail++; Console.WriteLine("  [FAIL] " + name + (detail.Length > 0 ? " → " + detail : "")); }
    }

    private static void Eq(string name, object actual, object expected)
    {
        var a = actual?.ToString() ?? "";
        var e = expected?.ToString() ?? "";
        Check(name, a == e, "实际=" + a + " 期望=" + e);
    }

    private static void RunAll()
    {
        Console.WriteLine("== 1. Pb 编解码 ==");
        TestPb();
        Console.WriteLine("== 2. 信封与发送结构 ==");
        TestEnvelope();
        Console.WriteLine("== 3. Cookie / 签名 ==");
        TestAuth();
        Console.WriteLine("== 4. UidEra ==");
        TestUidEra();
        Console.WriteLine("== 5. ImgDec / Uploader 工具 ==");
        TestImgDec();
        Console.WriteLine("== 6. Cards / Packet / MsgCard ==");
        TestCards();
        Console.WriteLine("== 7. ApiClient 解析 ==");
        TestApiClient();
        Console.WriteLine("== 8. Archive / Config ==");
        TestStorage();
        Console.WriteLine("== 9. LocalApi ==");
        TestLocalApi().GetAwaiter().GetResult();
        Console.WriteLine("== 10. 私聊昵称 / 头像 ==");
        TestConvEnrich();
        Console.WriteLine("== 11. 撤回空条 ==");
        TestRecallNoise();
        Console.WriteLine("== 12. 发送失败 / 8610 风控识别 ==");
        TestSendResultRisk();
        Console.WriteLine("== 13. 外部 AI 思考强度 ==");
        TestAiThink();
        Console.WriteLine("== 14. 思考参数不兼容自动降级 ==");
        TestAiThinkFallbackAsync().GetAwaiter().GetResult();
    }

    // ------------------------------------------------------------ 13

    private static ApiClient.Req ThinkReq(string wire, string think) => new()
    {
        Base = "https://api.example/v1",
        Key = "k",
        Model = "m",
        Wire = wire,
        System = "sys",
        User = "hi",
        Think = think,
    };

    private static void TestAiThink()
    {
        Eq("NormalizeThink：LOW → low", ApiClient.NormalizeThink("LOW"), "low");
        Eq("NormalizeThink：未知值 → off", ApiClient.NormalizeThink("bogus"), "off");
        Eq("NormalizeThink：空串保留为空（基线）", ApiClient.NormalizeThink(""), "");
        Eq("NormalizeThink：null → off", ApiClient.NormalizeThink(null), "off");

        // openai-chat → reasoning_effort：off→none / low→low / high→high / max→xhigh；基线不带字段
        using (var d = JsonDocument.Parse(ApiClient.ChatBody(ThinkReq("openai-chat", "off"))))
            Eq("chat off → reasoning_effort=none", d.RootElement.GetProperty("reasoning_effort").GetString(), "none");
        using (var d = JsonDocument.Parse(ApiClient.ChatBody(ThinkReq("openai-chat", "low"))))
            Eq("chat low → reasoning_effort=low", d.RootElement.GetProperty("reasoning_effort").GetString(), "low");
        using (var d = JsonDocument.Parse(ApiClient.ChatBody(ThinkReq("openai-chat", "high"))))
            Eq("chat high → reasoning_effort=high", d.RootElement.GetProperty("reasoning_effort").GetString(), "high");
        using (var d = JsonDocument.Parse(ApiClient.ChatBody(ThinkReq("openai-chat", "max"))))
            Eq("chat max → reasoning_effort=xhigh", d.RootElement.GetProperty("reasoning_effort").GetString(), "xhigh");
        using (var d = JsonDocument.Parse(ApiClient.ChatBody(ThinkReq("openai-chat", ""))))
            Check("chat 基线（空 Think）不带 reasoning_effort", !d.RootElement.TryGetProperty("reasoning_effort", out _));

        // openai-responses → reasoning.effort：off→none / low/high/max 同名
        using (var d = JsonDocument.Parse(ApiClient.ResponsesBody(ThinkReq("openai-responses", "off"))))
            Eq("responses off → reasoning.effort=none", d.RootElement.GetProperty("reasoning").GetProperty("effort").GetString(), "none");
        using (var d = JsonDocument.Parse(ApiClient.ResponsesBody(ThinkReq("openai-responses", "low"))))
            Eq("responses low", d.RootElement.GetProperty("reasoning").GetProperty("effort").GetString(), "low");
        using (var d = JsonDocument.Parse(ApiClient.ResponsesBody(ThinkReq("openai-responses", "high"))))
            Eq("responses high", d.RootElement.GetProperty("reasoning").GetProperty("effort").GetString(), "high");
        using (var d = JsonDocument.Parse(ApiClient.ResponsesBody(ThinkReq("openai-responses", "max"))))
            Eq("responses max", d.RootElement.GetProperty("reasoning").GetProperty("effort").GetString(), "max");
        using (var d = JsonDocument.Parse(ApiClient.ResponsesBody(ThinkReq("openai-responses", ""))))
            Check("responses 基线不带 reasoning", !d.RootElement.TryGetProperty("reasoning", out _));

        // anthropic-messages → off: thinking.type=disabled；low/high/max: output_config.effort + max_tokens 上调
        using (var d = JsonDocument.Parse(ApiClient.AnthropicBody(ThinkReq("anthropic-messages", "off"))))
        {
            Eq("anthropic off → thinking.type=disabled", d.RootElement.GetProperty("thinking").GetProperty("type").GetString(), "disabled");
            Check("anthropic off 不带 output_config", !d.RootElement.TryGetProperty("output_config", out _));
            Eq("anthropic off → max_tokens 4096", d.RootElement.GetProperty("max_tokens").GetInt32(), 4096);
        }
        using (var d = JsonDocument.Parse(ApiClient.AnthropicBody(ThinkReq("anthropic-messages", "low"))))
        {
            Eq("anthropic low → output_config.effort=low", d.RootElement.GetProperty("output_config").GetProperty("effort").GetString(), "low");
            Eq("anthropic low → max_tokens 4096", d.RootElement.GetProperty("max_tokens").GetInt32(), 4096);
            Check("anthropic low 不带 thinking", !d.RootElement.TryGetProperty("thinking", out _));
        }
        using (var d = JsonDocument.Parse(ApiClient.AnthropicBody(ThinkReq("anthropic-messages", "high"))))
        {
            Eq("anthropic high → output_config.effort=high", d.RootElement.GetProperty("output_config").GetProperty("effort").GetString(), "high");
            Eq("anthropic high → max_tokens 8192", d.RootElement.GetProperty("max_tokens").GetInt32(), 8192);
        }
        using (var d = JsonDocument.Parse(ApiClient.AnthropicBody(ThinkReq("anthropic-messages", "max"))))
        {
            Eq("anthropic max → output_config.effort=max", d.RootElement.GetProperty("output_config").GetProperty("effort").GetString(), "max");
            Eq("anthropic max → max_tokens 16384", d.RootElement.GetProperty("max_tokens").GetInt32(), 16384);
        }
        using (var d = JsonDocument.Parse(ApiClient.AnthropicBody(ThinkReq("anthropic-messages", ""))))
        {
            Check("anthropic 基线不带 thinking/output_config",
                !d.RootElement.TryGetProperty("thinking", out _) && !d.RootElement.TryGetProperty("output_config", out _));
            Eq("anthropic 基线 → max_tokens 4096", d.RootElement.GetProperty("max_tokens").GetInt32(), 4096);
        }

        // 默认配置值 & 持久化形状
        Eq("AppConfig.AiThink 默认 off", new AppConfig().AiThink, "off");
    }

    // ------------------------------------------------------------ 14

    private static async Task TestAiThinkFallbackAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var bodies = new List<string>();
        var server = Task.Run(async () =>
        {
            for (int i = 0; i < 3; i++)
            {
                using var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                using var ns = client.GetStream();
                var ms = new MemoryStream();
                var buf = new byte[4096];
                int headerEnd = -1, contentLen = 0;
                while (true)
                {
                    int n = await ns.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                    if (n <= 0) break;
                    ms.Write(buf, 0, n);
                    if (headerEnd < 0)
                    {
                        var headText = Encoding.ASCII.GetString(ms.ToArray());
                        int idx = headText.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (idx >= 0)
                        {
                            headerEnd = idx + 4;
                            var m = System.Text.RegularExpressions.Regex.Match(headText[..idx], @"Content-Length:\s*(\d+)",
                                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            contentLen = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                        }
                    }
                    if (headerEnd >= 0 && ms.Length >= headerEnd + contentLen) break;
                }
                var arr = ms.ToArray();
                var body = headerEnd >= 0 ? Encoding.UTF8.GetString(arr, headerEnd, Math.Max(0, arr.Length - headerEnd)) : "";
                lock (bodies) bodies.Add(body);
                bool reject = i == 0;
                var json = reject
                    ? "{\"error\":{\"message\":\"Unsupported parameter: reasoning_effort\",\"type\":\"invalid_request_error\"}}"
                    : "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"ok\"}}]}";
                var payload = Encoding.UTF8.GetBytes(json);
                var head = "HTTP/1.1 " + (reject ? "400 Bad Request" : "200 OK")
                           + "\r\nContent-Type: application/json\r\nContent-Length: " + payload.Length
                           + "\r\nConnection: close\r\n\r\n";
                await ns.WriteAsync(Encoding.ASCII.GetBytes(head)).ConfigureAwait(false);
                await ns.WriteAsync(payload).ConfigureAwait(false);
                await ns.FlushAsync().ConfigureAwait(false);
            }
        });
        try
        {
            var req = new ApiClient.Req
            {
                Base = "http://127.0.0.1:" + port, Key = "k", Model = "think-fallback-test-model",
                Wire = "openai-chat", System = "s", User = "u", Think = "high", TimeoutMs = 15000,
            };
            var r1 = await ApiClient.ChatAsync(req).ConfigureAwait(false);
            Check("思考参数被 400 拒绝 → 自动去参重试成功", r1.Ok && r1.Text == "ok", r1.Error);
            var r2 = await ApiClient.ChatAsync(req).ConfigureAwait(false);
            Check("再次调用命中降级缓存直接成功", r2.Ok && r2.Text == "ok", r2.Error);
            try { await server.WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false); } catch (TimeoutException) { }
            Eq("共发 3 次请求（400 → 200 → 200）", bodies.Count, 3);
            if (bodies.Count >= 3)
            {
                Check("首次请求带 reasoning_effort=high", bodies[0].Contains("\"reasoning_effort\":\"high\""), bodies[0]);
                Check("重试请求不带思考参数", !bodies[1].Contains("reasoning_effort"), bodies[1]);
                Check("后续请求不再带思考参数（已记住不支持）", !bodies[2].Contains("reasoning_effort"), bodies[2]);
            }
        }
        finally
        {
            try { listener.Stop(); } catch { }
        }
    }

    // ------------------------------------------------------------ 12

    private static void TestSendResultRisk()
    {
        const string riskJson = "{\"status_code\":8610,\"tips\":\"\",\"status_msg\":{\"msg_type\":2,\"msg_content\":{\"tips\":\"\",\"template\":[]}},\"decision_type\":\"\",\"raw_check_code\":2,\"extra\":\"\",\"decision_conf\":\"\",\"popup_conf\":\"\",\"identity_verification_decision\":\"\"}";
        // 截图里的真实形态：8610 JSON 在 check_message（字段 6）里，Raw 只有 cmd/status/logid
        var risk = new SendResult
        {
            Ok = false, Status = 3, CheckCode = 2, CheckMessage = riskJson,
            HttpStatus = 200, Raw = "cmd=100 status=0 desc=OK\nlogid=2026122618301945D1828AB76C90A7375B http=200 bytes=339",
        };
        Check("8610：IsRiskControlled（JSON 在 CheckMessage）", risk.IsRiskControlled);
        Eq("8610：ExtractStatusCode(CheckMessage)", SendResult.ExtractStatusCode(riskJson), 8610);
        Eq("8610：ExtractStatusCode 无字段 → 0", SendResult.ExtractStatusCode("cmd=100 status=0 desc=OK"), 0);
        Check("8610：失败摘要含 status/checkCode", risk.FailureBrief.Contains("status=3") && risk.FailureBrief.Contains("checkCode=2"));

        // 普通 checkCode=2（ticket 过期等）：status_code 不是 8610 → 不是风控，应允许换票重试
        var ticket = new SendResult { Ok = false, Status = 3, CheckCode = 2, CheckMessage = "{\"status_code\":0,\"status_msg\":\"ticket expired\"}", Raw = "" };
        Check("非 8610 的 checkCode=2 → 不算风控", !ticket.IsRiskControlled);
        Eq("非 8610：ExtractStatusCode", SendResult.ExtractStatusCode(ticket.CheckMessage), 0);

        // 成功回包里即使出现 8610 字样也不算风控
        var ok = new SendResult { Ok = true, Status = 0, CheckCode = 0, CheckMessage = "", Raw = "logid=8610 http=200" };
        Check("成功回包不判风控", !ok.IsRiskControlled);

        // 8610 直接写在 Raw 里也能认出来（旧形态兼容）
        var rawRisk = new SendResult { Ok = false, Status = 3, CheckCode = 2, CheckMessage = "", Raw = "{\"status_code\":8610}" };
        Check("8610 在 Raw 里也能识别", rawRisk.IsRiskControlled);

        // 嵌套转义（check_message 是 JSON 字符串套 JSON）也能抠到
        var nested = new SendResult { Ok = false, Status = 3, CheckCode = 2, CheckMessage = "{\\\"status_code\\\":8610,\\\"raw_check_code\\\":2}" };
        Check("嵌套转义的 8610 也能识别", nested.IsRiskControlled);
    }

    // ------------------------------------------------------------ 11

    private static void TestRecallNoise()
    {
        // 场景 A：同 id 空壳（原版行为：服务端把 content 改成 {"recalled":true}）
        var a = new Msg { ConversationId = "c", ServerMsgId = 1, Content = "{\"recalled\":true}", RawKeep = "{\"text\":\"原文\"}" };
        Check("A 撤回：判为已撤回", a.Recalled);
        Eq("A 撤回：显示原文", a.EffectiveContent, "{\"text\":\"原文\"}");
        Check("A 撤回：不算空白条（要显示）", !MsgCard.IsBlankBubble(a));
        Check("A 撤回：HasKeptOriginal=true", a.HasKeptOriginal);

        // 真实存档形态：撤回前本机没收到过原文（离线），只有空壳
        var shell = new Msg { ConversationId = "c", ServerMsgId = 8, Content = "{\"aweType\":0,\"text\":\"Recall Content Hided\"}", RawKeep = "" };
        Check("离线撤回空壳：判为已撤回", shell.Recalled);
        Check("离线撤回空壳：HasKeptOriginal=false（UI 不再谎称保留原文）", !shell.HasKeptOriginal);
        Check("离线撤回空壳：不算空白条（走「未收到原文」提示）", !MsgCard.IsBlankBubble(shell));

        // 场景 B：服务端把原文清空，但本地留过原文
        var b = new Msg { ConversationId = "c", ServerMsgId = 2, Content = "", RawKeep = "{\"text\":\"别删我\"}" };
        Check("B 原文被清空：仍判为已撤回", b.Recalled);
        Eq("B 原文被清空：显示原文", b.EffectiveContent, "{\"text\":\"别删我\"}");
        Check("B 原文被清空：不算空白条（要显示）", !MsgCard.IsBlankBubble(b));

        // 场景 C：撤回后服务端单独推送的空通知条（没有原文）
        var c = new Msg { ConversationId = "c", ServerMsgId = 3, Content = "", RawKeep = "" };
        Check("C 空白通知条：不算已撤回", !c.Recalled);
        Check("C 空白通知条：应隐藏", MsgCard.IsBlankBubble(c));
        Check("C {} 空壳：应隐藏", MsgCard.IsBlankBubble(new Msg { ServerMsgId = 4, Content = "{}" }));
        Check("C [] 空壳：应隐藏", MsgCard.IsBlankBubble(new Msg { ServerMsgId = 5, Content = "[]" }));
        Check("C 全空白：应隐藏", MsgCard.IsBlankBubble(new Msg { ServerMsgId = 6, Content = "   " }));

        // 正常消息不被误伤
        var n = new Msg { ServerMsgId = 7, Content = "{\"text\":\"你好\"}", RawKeep = "{\"text\":\"你好\"}" };
        Check("正常消息：不隐藏且不算撤回", !MsgCard.IsBlankBubble(n) && !n.Recalled);
        Eq("正常消息 DisplayText", MsgCard.DisplayText(n.EffectiveContent, 7), "你好");
        Eq("空白消息 DisplayText 仍是（空消息）", MsgCard.DisplayText("", 7), "（空消息）");
    }

    // ------------------------------------------------------------ 10

    private static void TestConvEnrich()
    {
        var dir = Path.Combine(Path.GetTempPath(), "douim-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Archive.Init(dir);

        Check("占位名：空", Conv.IsPlaceholderName(""));
        Check("占位名：纯数字", Conv.IsPlaceholderName("123456", 123456));
        Check("占位名：任意纯数字", Conv.IsPlaceholderName("123456", 0));
        Check("占位名：uid 前缀", Conv.IsPlaceholderName("uid 123456", 123456));
        Check("占位名：正常昵称不算", !Conv.IsPlaceholderName("小明", 123456));
        Check("占位名：带数字昵称不算", !Conv.IsPlaceholderName("小明123", 123456));

        var cv = new Conv { ConversationId = "0:1:1:123456", Type = 1, ToUserId = 123456, Name = "" };
        Eq("私聊无名 → uid 123456（不是裸数字）", cv.DisplayName(), "uid 123456");
        cv.Name = "123456";
        Eq("私聊名字=纯数字 → 不显示裸数字", cv.DisplayName(), "uid 123456");
        Archive.SaveName("123456", "阿明");
        Eq("私聊无名 → 回退持久化昵称表", cv.DisplayName(), "阿明");
        cv.Name = "小明";
        Eq("私聊有真名 → 真名优先", cv.DisplayName(), "小明");
        cv.Alias = "备注名";
        Eq("备注名最优先", cv.DisplayName(), "备注名");

        var g = new Conv { ConversationId = "0:2:1:2", Type = 2, Name = "", Members = 5 };
        Eq("群无名 → 群5人", g.DisplayName(), "群5人");
        g.GroupName = "家人群";
        Eq("群名优先", g.DisplayName(), "家人群");

        Eq("CleanName 去 [单聊] 前缀与未读数", ImClient.CleanName("[单聊] 五月雨  (63)"), "五月雨");
        Eq("CleanName 去 [群聊] 前缀", ImClient.CleanName("[群聊] 摸鱼群"), "摸鱼群");

        const string web = "{\"user\":{\"nickname\":\"阿明\",\"sec_uid\":\"MS4wLjABxxxx\",\"avatar_larger\":{\"url_list\":[\"https://p3-pc.douyinpic.com/aweme/100x100/a.jpeg\"]}}}";
        var pi = ProfileApi.ParsePeerJson(web);
        Eq("ParsePeerJson 昵称", pi.Nickname, "阿明");
        Eq("ParsePeerJson 头像", pi.Avatar, "https://p3-pc.douyinpic.com/aweme/100x100/a.jpeg");
        Eq("ParsePeerJson sec_uid", pi.SecUid, "MS4wLjABxxxx");

        Check("Needs 私聊缺名缺头像", ConvEnricher.Needs(new Conv { Type = 1, ConversationId = "c1", ToUserId = 1, Name = "", Avatar = "" }));
        Check("Needs 私聊齐全 → false", !ConvEnricher.Needs(new Conv { Type = 1, ConversationId = "c2", ToUserId = 1, Name = "小明", Avatar = "https://x/a.jpg" }));
        Check("Needs 私聊名=纯数字仍要补", ConvEnricher.Needs(new Conv { Type = 1, ConversationId = "c5", ToUserId = 1, Name = "1", Avatar = "https://x/a.jpg" }));
        Check("Needs 群缺头像", ConvEnricher.Needs(new Conv { Type = 2, ConversationId = "c3", Avatar = "", GroupName = "g", CreateTime = 1, OwnerUid = 1 }));
        Check("Needs 存档会话不补", !ConvEnricher.Needs(new Conv { Type = 1, ConversationId = "c4", ToUserId = 1, Name = "小明", Avatar = "", Archived = true }));
    }

    // ------------------------------------------------------------ 1

    private static void TestPb()
    {
        var w = new PbWriter();
        w.Vint(1, 0);                 // 0 不写
        w.Vint(2, 150);
        w.VintForce(3, 0);            // 强制写 0
        w.Str(4, "抖音ABC");
        w.MapStr(5, "s:client_message_id", "abc123");
        var sub = new PbWriter(); sub.VintForce(1, 9); sub.Str(2, "inner");
        w.Sub(6, sub);
        var bytes = w.ToByteArray();

        var fs = Pb.Parse(bytes);
        Check("vint 0 被省略", Pb.First(fs, 1) == null);
        Eq("vint 150", Pb.Num(fs, 2), 150);
        Check("vintForce 0 保留", Pb.First(fs, 3) != null && Pb.Num(fs, 3) == 0);
        Eq("utf8 字符串", Pb.Str(fs, 4), "抖音ABC");
        var map = Pb.First(fs, 5);
        Eq("map key", map.AsMapKey(), "s:client_message_id");
        Eq("map value", map.AsMapValue(), "abc123");
        var s = Pb.First(fs, 6).Msg();
        Eq("sub field1", Pb.Num(s, 1), 9);
        Eq("sub field2", Pb.Str(s, 2), "inner");

        // 大于 7 bit 的 varint
        var w2 = new PbWriter(); w2.VintForce(1, 300); w2.VintForce(2, 1L << 40);
        var f2 = Pb.Parse(w2.ToByteArray());
        Eq("varint 300", Pb.Num(f2, 1), 300);
        Eq("varint 1<<40", Pb.Num(f2, 2), 1L << 40);

        // 空串不写
        var w3 = new PbWriter(); w3.Str(1, "");
        Check("空串被省略", w3.ToByteArray().Length == 0);
    }

    // ------------------------------------------------------------ 2

    private static void TestEnvelope()
    {
        var im = new ImClient("TOKEN123", "99887766", "sessionid=abc");
        var reqBody = new PbWriter(); reqBody.VintForce(1, 777);
        var env = im.BuildRequest(2006, reqBody, 1);
        var fs = Pb.Parse(env);
        Eq("env.1 cmd", Pb.Num(fs, 1), 2006);
        Check("env.2 sequence 自增", Pb.Num(fs, 2) > 0);
        Eq("env.3 sdk", Pb.Str(fs, 3), "1.0.0");
        Eq("env.4 token", Pb.Str(fs, 4), "TOKEN123");
        Eq("env.5 refer", Pb.Num(fs, 5), 3);
        Eq("env.6 inbox", Pb.Num(fs, 6), 1);
        Eq("env.7 build", Pb.Str(fs, 7), "douyin_pc");
        Eq("env.9 deviceId=uid", Pb.Str(fs, 9), "99887766");
        Eq("env.10 channel", Pb.Str(fs, 10), "channel_pc_web");
        Eq("env.11 device_platform", Pb.Str(fs, 11), "douyin_pc");
        Eq("env.12", Pb.Str(fs, 12), "web");
        Eq("env.13 os", Pb.Str(fs, 13), "Windows 10");
        Eq("env.14 version", Pb.Str(fs, 14), "1.0.0");
        Eq("env.18 auth_type", Pb.Num(fs, 18), 1);
        Eq("env.21 access", Pb.Str(fs, 21), "douyin_web");
        Eq("env.22 biz", Pb.Str(fs, 22), "web_sdk");
        var body = Pb.First(fs, 8);
        Check("env.8 body 存在", body != null);
        Eq("body.field1", Pb.Num(body.Msg(), 1), 777);
        Check("sequence 递增", Pb.Num(Pb.Parse(im.BuildRequest(1, null)), 2) > Pb.Num(fs, 2));

        var hint = ImClient.BuildRefHint(123456789, 7, "小明", new string('长', 80), 42, "MS4w");
        Check("RefHint.version", hint.Contains("\"version\":1"));
        Check("RefHint.refmsg_type", hint.Contains("\"refmsg_type\":7"));
        Check("RefHint.nickname", hint.Contains("\"nickname\":\"小明\""));
        Check("RefHint.content 截断 60", hint.Contains("…"));
        Check("RefHint.refsec", hint.Contains("\"refmsg_sec_uid\":\"MS4w\""));
        Check("clientMsgId 32 位无横线", ImClient.NewClientMsgId().Length == 32 && !ImClient.NewClientMsgId().Contains('-'));

        Check("isRecalled true", ImClient.IsRecalled("{\"recalled\":true}"));
        Check("isRecalled String", ImClient.IsRecalled("Recall Content Hided"));
        Check("isRecalled false", !ImClient.IsRecalled("{\"text\":\"hello\"}"));
        Check("cleanName 去未读数", ImClient.CleanName("小明 (56)") == "小明");
    }

    // ------------------------------------------------------------ 3

    private static void TestAuth()
    {
        var cookie = "ttwid=1%7Cabc; sessionid=0123456789abcdef0123456789abcdef; passport_csrf_token=xyz";
        Check("HasSession", CookieStore.HasSession(cookie));
        Eq("SessionId", CookieStore.SessionId(cookie), "0123456789abcdef0123456789abcdef");
        Eq("Cookie Get", CookieStore.Get(cookie, "ttwid"), "1%7Cabc");
        Check("无 session 不通过", !CookieStore.HasSession("ttwid=1"));
        Eq("Normalize 去 Cookie: 前缀", CookieStore.Normalize("Cookie: a=1; b=2; "), "a=1; b=2");

        Eq("Token 兜底 sessionid", ImTokenHelper.ResolveToken("", cookie), "0123456789abcdef0123456789abcdef");
        Eq("Token 页面值优先", ImTokenHelper.ResolveToken("page-token", cookie), "page-token");
        Check("抓取脚本包含 im/token 与 profile/self", ImTokenHelper.StartGrabJs.Contains("/aweme/v1/web/im/token/") && ImTokenHelper.StartGrabJs.Contains("profile/self"));

        // 网页签名：式 1 的封闭形式
        var ts = 1765000000L;
        var (tail, sig) = WebSign.Sign("device_platform=webapp&aid=6383", "UIFID_TEST", ts);
        Eq("tail", tail, "device_platform=webapp&aid=6383&uifid=UIFID_TEST&timestamp=1765000000");
        var expect = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(
            "UIFID_TEST_1765000000_A96D855A08C0A9707F8BEF0D9A527E4E_" + tail))).ToLowerInvariant();
        Eq("sig", sig, expect);
        Eq("sig 长度 32", sig.Length, 32);
    }

    // ------------------------------------------------------------ 4

    private static void TestUidEra()
    {
        long uid19 = (1750000000L << 32) | 12345L;
        Check("构造的 19 位 uid", uid19.ToString().Length == 19, uid19.ToString());
        var e19 = UidEra.Of(uid19);
        Check("19 位秒级精确", e19.Exact && e19.RegSec == 1750000000L, e19.Note);
        Check("19 位 Text 是日期", e19.Text().Length >= 10);

        var e16 = UidEra.Of(1428992248785912L);
        Check("16 位号段 2019~2022", !e16.Exact && e16.LoYear == 2019 && e16.HiYear == 2022, e16.Text());

        // 11 位号段 2016~2019，short_id 5 亿落在 [1e8,1e9) → 2018 上界收窄
        var e11 = UidEra.Of(20000000000L, 500_000_000L);
        Check("11 位号段", e11.LoYear == 2016 && e11.HiYear == 2018, e11.LoYear + "~" + e11.HiYear + " " + e11.Note);

        var best = UidEra.Best(uid19, 0, 1600000000L);
        Check("服务端 register_time 优先", best.Exact && best.RegSec == 1600000000L);
        Eq("FmtDay 非法值", UidEra.FmtDay(0), "");
        Check("FmtDay 正常", UidEra.FmtDay(1750000000).StartsWith("2025-"));
    }

    // ------------------------------------------------------------ 5

    private static void TestImgDec()
    {
        // AES-256-GCM 往返：key=hex(skey)，IV=密文前 12 字节，tag=末尾 16 字节
        var key = RandomNumberGenerator.GetBytes(32);
        var skey = Convert.ToHexString(key).ToLowerInvariant();
        var iv = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes("RIFF....WEBP-fake-image-payload");
        var ct = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(iv, plain, ct, tag);
        var cipher = iv.Concat(ct).Concat(tag).ToArray();

        var dec = ImgDec.Decrypt(cipher, skey);
        Check("GCM 解密往返", dec != null && dec.SequenceEqual(plain));
        var wrongKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        Check("错误 skey → null", ImgDec.Decrypt(cipher, wrongKey) == null);
        var same = ImgDec.Decrypt(cipher, "not-hex-skey");
        Check("非 hex skey 原样返回", same != null && same.SequenceEqual(cipher));
        Check("isHex", ImgDec.IsHex("0a1B") && !ImgDec.IsHex("0x12") && !ImgDec.IsHex("abc"));

        var iv2 = new byte[] { 0x01, 0x02, 0x03 };
        var webp = Encoding.ASCII.GetBytes("RIFF\0\0\0\0WEBPVP8 ").Concat(new byte[8]).ToArray();
        Eq("sniff webp", ImgDec.Sniff(webp), "webp");
        Eq("sniff png", ImgDec.Sniff(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0, 0, 0, 0, 0 }), "png");
        Eq("sniff jpg", ImgDec.Sniff(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0 }), "jpg");
        var heic = new byte[16]; heic[4] = (byte)'f'; heic[5] = (byte)'t'; heic[6] = (byte)'y'; heic[7] = (byte)'p';
        heic[8] = (byte)'h'; heic[9] = (byte)'e'; heic[10] = (byte)'i'; heic[11] = (byte)'c';
        Eq("sniff heic", ImgDec.Sniff(heic), "heic");
        Eq("extOf jpg", ImgDec.ExtOf("jpg"), ".jpg");

        Eq("CRC32(123456789)", Uploader.Crc32Hex(Encoding.ASCII.GetBytes("123456789")), "cbf43926");
        Eq("CRC32 8 位小写", Uploader.Crc32Hex(new byte[] { 0 }).Length, 8);
        Eq("SHA256(abc)", Uploader.Sha256Hex(Encoding.ASCII.GetBytes("abc")), "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
        Eq("Rfc3986 空格", Uploader.Rfc3986("a b"), "a%20b");
        Eq("Rfc3986 保留 -_.~", Uploader.Rfc3986("a-_.~"), "a-_.~");
        Eq("Rfc3986 斜杠", Uploader.Rfc3986("a/b"), "a%2Fb");
        Eq("Md5Hex", Uploader.Md5Hex(Encoding.ASCII.GetBytes("abc")), "900150983cd24fb0d6963f7d28e17f72");
    }

    // ------------------------------------------------------------ 6

    private static void TestCards()
    {
        Check("Presets 数量 ≥ 40", CardsLib.Presets.Length >= 40, CardsLib.Presets.Length.ToString());
        Eq("PresetNames 对齐", CardsLib.PresetNames.Length, CardsLib.Presets.Length);

        // 文本卡
        var t = CardsLib.Text("你好 \"世界\"\n第二行");
        using (var doc = JsonDocument.Parse(t))
        {
            var root = doc.RootElement;
            Eq("Text.aweType", root.GetProperty("aweType").GetInt32(), 700);
            Eq("Text.text", root.GetProperty("text").GetString(), "你好 \"世界\"\n第二行");
            Eq("Text.richTextInfos[0].text", root.GetProperty("richTextInfos")[0].GetProperty("text").GetString(), "你好 \"世界\"\n第二行");
        }
        // 蓝字艾特卡
        var at = CardsLib.AtCard("喂 看这里", "1428992248785912", "6672657342376444429");
        using (var doc = JsonDocument.Parse(at))
        {
            var rt0 = doc.RootElement.GetProperty("richTextInfos")[0];
            Eq("At.infoType", rt0.GetProperty("infoType").GetInt32(), 1);
            Eq("At.info.uid", rt0.GetProperty("info").GetProperty("uid").GetString(), "1428992248785912");
            Eq("At.info.con_id", rt0.GetProperty("info").GetProperty("con_id").GetString(), "6672657342376444429");
        }
        // 视频卡 / 位置卡 / 商品卡 必须全是合法 JSON
        using (JsonDocument.Parse(CardsLib.AwemeCard("7412345678901234567", "标题", "作者", "", CardsLib.Logo))) { }
        using (var doc = JsonDocument.Parse(CardsLib.LocationCard("西湖", 30.25, 120.15)))
        {
            Eq("Location.lat", doc.RootElement.GetProperty("lat").GetDouble(), 30.25);
            Eq("Location.lng", doc.RootElement.GetProperty("lng").GetDouble(), 120.15);
            Eq("Location.title", doc.RootElement.GetProperty("title").GetString(), "西湖");
        }
        using (JsonDocument.Parse(CardsLib.LiveCard("7300000000000000000", "主播", ""))) { }
        using (JsonDocument.Parse(CardsLib.GoodCard("3500000000000000000", "商品", ""))) { }
        using (JsonDocument.Parse(CardsLib.CouponCard("7200000000000000000", "满100减20"))) { }
        using (JsonDocument.Parse(CardsLib.PoiCard("7000000000000000000", "餐厅", ""))) { }
        using (JsonDocument.Parse(CardsLib.RankingCard("热门榜"))) { }
        using (JsonDocument.Parse(CardsLib.MusicCard("7123456789012345678", "歌", ""))) { }
        using (JsonDocument.Parse(CardsLib.UserCard("1428992248785912", "朋友"))) { }
        using (JsonDocument.Parse(CardsLib.Emoji(510, "呲牙", "", 120, 120))) { }

        int bad = 0, total = 0;
        for (int i = 0; i < CardsLib.Presets.Length; i++)
        {
            var c = CardsLib.FromPreset(i, "示例消息", "123456", "30.1,120.2");
            total++;
            if (string.IsNullOrEmpty(c.Content) || c.Content[0] != '{') { bad++; Console.WriteLine("    预设不是 JSON: " + c.Name); continue; }
            try { using var _ = JsonDocument.Parse(c.Content); }
            catch { bad++; Console.WriteLine("    预设 JSON 非法: " + c.Name + " → " + c.Content); }
        }
        Eq("全部预设均产出合法 JSON", bad, 0);
        Check("预设总数=" + total, total >= 40);

        // Packet
        var p1 = Packet.Parse("/发包 t26 {\"link_url\":\"https://www.douyin.com/\"}");
        Check("Packet t26", p1.Ok && p1.MessageType == 26 && p1.Content.StartsWith("{\"link_url\""));
        var p2 = Packet.Parse("／发包 {\"aweType\":2502,\"uid\":\"1\",\"name\":\"x\"}");
        Check("Packet 全角斜杠 + aweType 推断", p2.Ok && p2.MessageType == 25);
        var p3 = Packet.Parse("/发包 {\"foo\":\"bar\"}");
        Check("Packet 未知当文本", p3.Ok && p3.MessageType == 7);
        var p4 = Packet.Parse("/发包 {\"aweType\":2502");
        Check("Packet 大括号不配对", !p4.Ok && p4.Note.Contains("不配对"));
        Eq("Packet aweToMsg 800", Packet.AweToMsg(800), 8);
        Eq("Packet PickMsgType music_id", Packet.PickMsgType("{\"music_id\":\"1\"}"), 22);

        // MsgCard
        var skey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var imgJson = "{\"aweType\":2702,\"resource_url\":{\"oid\":\"tos-cn-i-xxx/abc123\",\"skey\":\"" + skey + "\","
                      + "\"origin_url_list\":[\"https://p3.douyinpic.com/a~tplv-x-get:origin.heic\"],"
                      + "\"large_url_list\":[\"https://p3.douyinpic.com/a~tplv-x-get:large.webp\"],"
                      + "\"thumb_url_list\":[\"https://p3.douyinpic.com/a~tplv-x-get:thumb.webp\"]}}";
        var mc = MsgCard.Of(imgJson, 2);
        Check("图片消息 → KindImage", mc.Kind == MsgCard.KindImage, "kind=" + mc.Kind);
        Check("图片消息 CanDecrypt", mc.CanDecrypt());
        Eq("加密链第 1 档 origin", mc.EncryptedChain()[0], "https://p3.douyinpic.com/a~tplv-x-get:origin.heic");
        Eq("加密链第 2 档 large", mc.EncryptedChain()[1], "https://p3.douyinpic.com/a~tplv-x-get:large.webp");
        Eq("skey 摘出", mc.Skey, skey);

        var inline = "{\"aweType\":2702,\"inline_pic\":\"" + Convert.ToBase64String(new byte[80]) + "\"}";
        var mc2 = MsgCard.Of(inline, 2);
        Check("inline_pic → data:image", mc2.Img.StartsWith("data:image/webp;base64,"));

        var video = CardsLib.AwemeCard("7412345678901234567", "我的视频", "小明", "", "");
        var mcv = MsgCard.Of(video, 8);
        Check("视频卡 → KindVideo", mcv.Kind == MsgCard.KindVideo, "kind=" + mcv.Kind);
        Eq("视频卡标题", mcv.Title, "我的视频");
        Eq("视频卡作者", mcv.Sub, "小明");

        var textCard = CardsLib.Text("纯文本哈哈");
        var mct = MsgCard.Of(textCard, 7);
        Check("文本卡不是卡片", mct.Kind == MsgCard.KindNone);
        Eq("PlainText 抠正文", MsgCard.PlainText(textCard), "纯文本哈哈");
        Eq("DisplayText 文本", MsgCard.DisplayText(textCard, 7), "纯文本哈哈");
        Check("DisplayText 卡片有摘要", MsgCard.DisplayText(video, 8).Contains("视频"));

        Check("AtMe infoType=1", MsgCard.AtMe("{\"richTextInfos\":[{\"info\":{\"uid\":\"42\",\"con_id\":\"c\"},\"infoType\":1}],\"text\":\"@你\"}", 42));
        Check("AtMe 别人不命中", !MsgCard.AtMe("{\"richTextInfos\":[{\"info\":{\"uid\":\"43\"},\"infoType\":1}]}", 42));
        Check("AtMe mention_users", MsgCard.AtMe("{\"mention_users\":[\"42\"]}", 42));
        var m = new Msg { Mentions = "1,42,3" };
        Check("MentionsMe", MsgCard.MentionsMe(m, 42));
        Check("isBlankContent {}", MsgCard.IsBlankContent(" {} "));
    }

    // ------------------------------------------------------------ 7

    private static void TestApiClient()
    {
        const string sse = "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"思考\"}}]}\n\n"
                           + "data: {\"choices\":[{\"delta\":{\"content\":\"你好\"}}]}\n\n"
                           + "data: {\"choices\":[{\"delta\":{\"content\":\"呀\"}}]}\n\n"
                           + "data: [DONE]\n";
        Eq("openai SSE 拼接正文", ApiClient.ExtractStream(sse), "你好呀");

        const string anth = "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"Hi \"}}\n\n"
                            + "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"there\"}}\n\n";
        Eq("anthropic SSE", ApiClient.ExtractStream(anth), "Hi there");

        const string respSse = "data: {\"type\":\"response.output_text.delta\",\"delta\":\"复\"}\n\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"活\"}\n\n";
        Eq("responses SSE", ApiClient.ExtractStream(respSse), "复活");

        Eq("openai-chat 回包", ApiClient.Extract("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"在的\"}}]}", "openai-chat"), "在的");
        Eq("anthropic 回包", ApiClient.Extract("{\"content\":[{\"type\":\"text\",\"text\":\"你好\"}]}", "anthropic-messages"), "你好");
        Eq("responses output_text", ApiClient.Extract("{\"output_text\":\"直接给\"}", "openai-responses"), "直接给");
        Eq("responses output[]", ApiClient.Extract("{\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"嵌套\"}]}]}", "openai-responses"), "嵌套");

        // 抖音 AI SSE：generation_spans[].text.content
        const string dy = "data: {\"data\":[{\"display\":{\"display\":{\"generation_spans\":[{\"text\":{\"content\":\"第一段\"}}]}}}]}\n\n"
                          + "data: {\"data\":[{\"display\":{\"display\":{\"generation_spans\":[{\"text\":{\"content\":\"第二段\"}}]}}}]}\n\n";
        Eq("抖音 AI SSE 拼接", ApiClient.ParseDouyinSse(dy), "第一段第二段");
        Eq("抖音 AI 去掉长数字", ApiClient.ParseDouyinSse("data: {\"generation_spans\":[{\"text\":{\"content\":\"看7706120540492755215这个\"}}]}\n\n"), "看这个");

        var req = new ApiClient.Req { Model = "m1", System = "sys", User = "hi" };
        using (var d = JsonDocument.Parse(ApiClient.ChatBody(req)))
        {
            Eq("ChatBody.model", d.RootElement.GetProperty("model").GetString(), "m1");
            Eq("ChatBody.messages[0].role", d.RootElement.GetProperty("messages")[0].GetProperty("role").GetString(), "system");
            Check("ChatBody.stream=false", d.RootElement.GetProperty("stream").GetBoolean() == false);
        }
        using (var d = JsonDocument.Parse(ApiClient.AnthropicBody(req)))
        {
            Eq("AnthropicBody.system", d.RootElement.GetProperty("system").GetString(), "sys");
            Check("AnthropicBody.max_tokens", d.RootElement.GetProperty("max_tokens").GetInt32() == 4096);
        }
        using (var d = JsonDocument.Parse(ApiClient.ResponsesBody(req)))
        {
            Eq("ResponsesBody.input 数组长度", d.RootElement.GetProperty("input").GetArrayLength(), 2);
        }

        // 系统提示词
        var cfg = new AppConfig();
        var sys = Prompts.BuildSystem(cfg);
        Check("系统提示词含卡片语法", sys.Contains("[[card:web]]") && sys.Contains("[[card:at]]"));
        Check("FdSplit 默认关 → 提示不要 [fd]", sys.Contains("不要输出 [fd]"));
        cfg.FdSplit = true;
        Check("FdSplit 开 → 提示可分段", Prompts.BuildSystem(cfg).Contains("用 [fd] 分隔"));

        // 离线测试 ChatAsync 的空参数报错（不发网络）
        var bad = ApiClient.ChatAsync(new ApiClient.Req { Base = "", Model = "x" }).GetAwaiter().GetResult();
        Check("ChatAsync 空 base 报错", !bad.Ok && bad.Error.Contains("接口地址"));
        var bad2 = ApiClient.ChatAsync(new ApiClient.Req { Base = "https://x.example", Model = "" }).GetAwaiter().GetResult();
        Check("ChatAsync 空 model 报错", !bad2.Ok && bad2.Error.Contains("模型"));
    }

    // ------------------------------------------------------------ 8

    private static void TestStorage()
    {
        var dir = Path.Combine(Path.GetTempPath(), "douim-tests-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Archive.Init(dir);
            var origContent = "{\"text\":\"不要撤回我\"}";
            var m1 = new Msg { ConversationId = "0:1:1:2", ServerMsgId = 1001, Sender = 2, MessageType = 7, Content = origContent, CreateTime = 1750000000 };
            Archive.ApplyKeep(m1);
            Eq("ApplyKeep 原文", m1.RawKeep, origContent);
            Eq("原文入表", Archive.OrigOf("0:1:1:2", 1001), origContent);

            var recalled = new Msg { ConversationId = "0:1:1:2", ServerMsgId = 1001, Sender = 2, MessageType = 7, Content = "{\"recalled\":true}", CreateTime = 1750000000 };
            Archive.ApplyKeep(recalled);
            Eq("撤回空壳 → 原文顶回", recalled.RawKeep, origContent);
            Eq("撤回后 EffectiveContent", recalled.EffectiveContent, origContent);
            Check("recalled 不覆盖原文表", Archive.OrigOf("0:1:1:2", 1001) == origContent);

            var added = Archive.SaveMessages("0:1:1:2", new[] { m1, recalled });
            Eq("SaveMessages 去重", added, 1);
            var loaded = Archive.LoadMessages("0:1:1:2");
            Eq("LoadMessages 条数", loaded.Count, 1);
            Eq("LoadMessages 保留原文", loaded[0].EffectiveContent, origContent);

            Archive.SaveName("2", "小明");
            Eq("NameOf", Archive.NameOf("2"), "小明");

            var conv = new Conv { ConversationId = "0:1:1:2", Type = 1, ToUserId = 2, Name = "小明", ShortId = 99 };
            Archive.SaveConvs(new[] { conv });
            Eq("SaveConvs/LoadConvs", Archive.LoadConvs().Count, 1);
            var ghost = Archive.MergeGhosts(new List<Conv>());
            Check("Ghost 会话挂回", ghost.Count == 1 && ghost[0].Archived && ghost[0].ArchivedCount == 1);
            Check("CountMessages", Archive.CountMessages("0:1:1:2") == 1);

            // ConfigStore
            var store = new ConfigStore(dir);
            Check("默认 LocalPort=8791", store.Config.LocalPort == 8791);
            Check("默认后端 douyin", store.Config.AiBackend == "douyin");
            Check("默认 SlowPoll", store.Config.SlowPoll);
            Check("自动生成 LocalKey", store.Config.LocalKey.Length >= 16);
            store.Config.Uid = "777";
            store.Config.BlackAdd("0:1:1:2");
            store.Config.HideConv("0:1:3:4");
            store.Config.Cursors["syncVersion"] = 12345;
            store.Save();
            var store2 = new ConfigStore(dir);
            Eq("重读 config.Uid", store2.Config.Uid, "777");
            Check("黑名单持久化", store2.Config.IsBlack("0:1:1:2"));
            Check("隐藏持久化", store2.Config.IsHidden("0:1:3:4"));
            Eq("游标持久化", store2.Config.CursorOf("syncVersion"), 12345);
            Check("白名单空=全放", store2.Config.IsWhitelisted("any"));
            store2.Config.Whitelist = "0:1:1:2";
            Check("白名单命中", store2.Config.IsWhitelisted("0:1:1:2"));
            Check("白名单未命中", !store2.Config.IsWhitelisted("0:1:9:9"));
            Check("管理员匹配", new AppConfig { Admins = "1, 42" }.IsAdmin(42));
            Eq("BlackRemove", new AppConfig { Blacklist = "a,b" }.BlackRemove("a"), "b");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ------------------------------------------------------------ 9

    private static async Task TestLocalApi()
    {
        var dir = Path.Combine(Path.GetTempPath(), "douim-tests-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            int freePort;
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            freePort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var store = new ConfigStore(dir);
            store.Config.LocalPort = freePort;
            store.Config.Uid = "10001";
            store.Config.Blacklist = "";
            store.Save();

            var im = new ImClient("token", "10001", "sessionid=x");
            var engine = new AutoReply(store, im);
            var server = new LocalHttpServer(store, im, engine)
            {
                FocusConvId = "0:1:10001:20002",
                ConvFinder = id => id == "0:1:10001:20002" ? new Conv { ConversationId = id, Type = 1, ShortId = 5, ToUserId = 20002, Name = "测试对象" } : null,
                ConvsProvider = () => new List<Conv> { new() { ConversationId = "0:1:10001:20002", Type = 1, ShortId = 5, ToUserId = 20002, Name = "测试对象" } },
            };
            int bound = server.Start();
            Eq("LocalApi 绑定端口", bound, freePort);
            Check("LocalApi Listening", server.Listening);

            using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + bound + "/"), Timeout = TimeSpan.FromSeconds(10) };

            // 无 key → 401
            var r401 = await http.GetAsync("ping");
            Eq("无 key /ping → 401", (int)r401.StatusCode, 401);

            // /handshake 不校验 key
            var hs = await http.GetStringAsync("handshake?pa=test");
            using (var d = JsonDocument.Parse(hs))
            {
                Check("handshake ok", d.RootElement.GetProperty("ok").GetBoolean());
                var hkey = d.RootElement.GetProperty("key").GetString();
                Eq("handshake key = config.LocalKey", hkey, store.Config.LocalKey);
                Eq("handshake name", d.RootElement.GetProperty("name").GetString(), "douim");
                Eq("handshake port", d.RootElement.GetProperty("port").GetInt32(), bound);
            }
            var key = store.Config.LocalKey;

            HttpRequestMessage Req(HttpMethod m, string url, string body = null)
            {
                var rq = new HttpRequestMessage(m, url);
                rq.Headers.TryAddWithoutValidation("X-DouIM-Key", key);
                if (body != null) rq.Content = new StringContent(body, Encoding.UTF8, "application/json");
                return rq;
            }
            async Task<JsonDocument> Json(HttpMethod m, string url, string body = null)
            {
                var resp = await http.SendAsync(Req(m, url, body));
                var txt = await resp.Content.ReadAsStringAsync();
                Check("[本地API] " + m + " " + url + " → 200", (int)resp.StatusCode == 200, txt.Length > 200 ? txt[..200] : txt);
                return JsonDocument.Parse(txt);
            }

            using (var d = await Json(HttpMethod.Get, "ping"))
                Eq("/ping name", d.RootElement.GetProperty("name").GetString(), "douim");

            using (var d = await Json(HttpMethod.Get, "status"))
            {
                Check("/status logged", !d.RootElement.GetProperty("logged").GetBoolean());
                Eq("/status focus", d.RootElement.GetProperty("focus").GetString(), "0:1:10001:20002");
            }
            using (var d = await Json(HttpMethod.Get, "convs?n=10"))
            {
                Eq("/convs 数量", d.RootElement.GetProperty("items").GetArrayLength(), 1);
                Eq("/convs[0].id", d.RootElement.GetProperty("items")[0].GetProperty("id").GetString(), "0:1:10001:20002");
            }
            using (var d = await Json(HttpMethod.Get, "find?q=测试"))
                Eq("/find 数量", d.RootElement.GetProperty("items").GetArrayLength(), 1);
            using (var d = await Json(HttpMethod.Get, "conv?id=0:1:10001:20002"))
            {
                Eq("/conv short", d.RootElement.GetProperty("short").GetInt64(), 5);
                Eq("/conv typeLabel", d.RootElement.GetProperty("typeLabel").GetString(), "单聊");
            }
            using (var d = await Json(HttpMethod.Get, "net"))
                Check("/net summary 非空", d.RootElement.GetProperty("summary").GetString().Length > 0);
            using (var d = await Json(HttpMethod.Get, "log?n=5"))
                Check("/log lines 是数组", d.RootElement.GetProperty("lines").ValueKind == JsonValueKind.Array);
            using (var d = await Json(HttpMethod.Get, "config"))
            {
                Check("/config useDsh=false", !d.RootElement.GetProperty("useDsh").GetBoolean());
                Check("/config appReply=true", d.RootElement.GetProperty("appReply").GetBoolean());
                Eq("/config port", d.RootElement.GetProperty("port").GetInt32(), freePort);
            }
            using (var d = await Json(HttpMethod.Post, "config", "{\"admins\":\"42,43\",\"whitelist\":\"0:1:1:2\",\"contextSize\":\"30\",\"apiModel\":\"m-test\"}"))
            {
                Eq("POST /config admins", d.RootElement.GetProperty("admins").GetString(), "42,43");
                Eq("POST /config contextSize", d.RootElement.GetProperty("contextSize").GetInt32(), 30);
            }
            Check("config 落盘", store.Config.Admins == "42,43" && store.Config.ContextSize == 30 && store.Config.AiModel == "m-test");

            using (var d = await Json(HttpMethod.Get, "black_add?conv=0:1:1:2"))
                Check("black_add", d.RootElement.GetProperty("blacklist").GetString().Contains("0:1:1:2"));
            using (var d = await Json(HttpMethod.Get, "black_rm?conv=0:1:1:2"))
                Check("black_rm", !d.RootElement.GetProperty("blacklist").GetString().Contains("0:1:1:2"));

            // /inbox：AI 关闭时为空
            using (var d = await Json(HttpMethod.Get, "inbox?since=0"))
                Eq("/inbox 未开代聊为空", d.RootElement.GetProperty("items").GetArrayLength(), 0);
            store.Config.AiEnabled = true;
            Inbox.Clear();
            Inbox.Push("0:1:10001:20002", 1, 5, 20002, "测试对象", "在吗", 1750000000, false, false, false, "", 555, 7);
            using (var d = await Json(HttpMethod.Get, "inbox?since=0"))
            {
                Eq("/inbox 条数", d.RootElement.GetProperty("items").GetArrayLength(), 1);
                Eq("/inbox[0].text", d.RootElement.GetProperty("items")[0].GetProperty("text").GetString(), "在吗");
                Eq("/inbox[0].msgId 是字符串", d.RootElement.GetProperty("items")[0].GetProperty("msgId").GetString(), "555");
                Eq("/inbox[0].from 是字符串", d.RootElement.GetProperty("items")[0].GetProperty("from").GetString(), "20002");
            }
            using (var d = await Json(HttpMethod.Get, "dsh_ready"))
            {
                Check("/dsh_ready ok（刚请求过）", d.RootElement.GetProperty("ok").GetBoolean());
                Check("/dsh_ready useDsh=false", !d.RootElement.GetProperty("useDsh").GetBoolean());
            }
            using (var d = await Json(HttpMethod.Get, "heat"))
                Check("/heat ok", d.RootElement.GetProperty("ok").GetBoolean());
            using (var d = await Json(HttpMethod.Get, "take?seq=1"))
                Eq("/take last", d.RootElement.GetProperty("last").GetInt64(), 1);

            server.Stop();
            Check("Stop 后不再监听", !server.Listening);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ------------------------------------------------------------ selftest（真实网络，需要 cookie）

    private static async Task<int> SelfTestAsync(string[] args)
    {
        string cookie = null, uidArg = null, cookieFile = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--cookie" && i + 1 < args.Length) cookie = args[++i];
            else if (args[i] == "--uid" && i + 1 < args.Length) uidArg = args[++i];
            else if (args[i] == "--cookie-file" && i + 1 < args.Length) cookieFile = args[++i];
        }
        if (cookie == null && cookieFile != null && File.Exists(cookieFile)) cookie = File.ReadAllText(cookieFile);
        if (string.IsNullOrWhiteSpace(cookie))
        {
            Console.WriteLine("用法: DouIM.Tests --selftest --cookie \"sessionid=...; ...\" [--uid 123]");
            Console.WriteLine("   或: DouIM.Tests --selftest --cookie-file cookie.txt [--uid 123]");
            return 2;
        }
        cookie = CookieStore.Normalize(cookie);
        var sid = CookieStore.SessionId(cookie);
        Console.WriteLine("== 协议层自检（2006 会话列表）==");
        Console.WriteLine("cookie 长度: " + cookie.Length + ", 含 sessionid: " + (sid.Length > 0 ? "是（" + sid.Length + " 字符）" : "否"));
        Console.WriteLine("token(兜底): sessionid → " + (sid.Length > 0 ? sid[..Math.Min(6, sid.Length)] + "…" : "(空)"));
        if (sid.Length == 0)
        {
            Console.WriteLine("❌ 没有 sessionid，无法调用 IM 接口");
            return 2;
        }
        string uid = uidArg;
        if (string.IsNullOrEmpty(uid))
        {
            Console.WriteLine("fetch profile/self 以获取 uid …");
            var self = await ProfileApi.FetchSelfAsync(cookie).ConfigureAwait(false);
            if (self.Uid > 0) uid = self.Uid.ToString();
            Console.WriteLine("profile/self → uid=" + (uid ?? "(空)") + " nick=" + self.Nickname);
        }
        if (string.IsNullOrEmpty(uid))
        {
            Console.WriteLine("❌ 拿不到 uid，请用 --uid 指定（原版把 uid 当 deviceId 放进信封）");
            return 3;
        }
        var im = new ImClient(sid, uid, cookie);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var convs = await im.ListConversationsAsync().ConfigureAwait(false);
        Console.WriteLine("耗时 " + sw.ElapsedMilliseconds + " ms；" + ImClient.NetSummary());
        if (convs.Count == 0)
        {
            Console.WriteLine("⚠️ 没有拉到会话：diagnostics（不含任何凭据）:");
            Console.WriteLine(im.LastDiag);
            return 4;
        }
        Console.WriteLine("共 " + convs.Count + " 个会话：");
        foreach (var c in convs.Take(30))
        {
            Console.WriteLine("  " + c.Pretty() + "  id=" + c.ConversationId + " short=" + c.ShortId + " unread=" + c.Unread
                              + (c.CreateTime > 0 ? " create=" + UidEra.FmtDay(c.CreateTime) : ""));
        }
        return 0;
    }
}
