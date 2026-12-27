using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DouIM.Core.Ai;

/// <summary>
/// AI 后端调用（ApiClient.java 的三条 wire + 抖音 AI 反代，精简为桌面端用得到的部分）：
///   openai-chat          POST {base}/chat/completions
///   anthropic-messages   POST {base}/messages          （x-api-key + anthropic-version）
///   openai-responses     POST {base}/responses
///   douyin-search        GET  so.douyin.com/aweme/v2/search/ai/stream/（免登录 SSE，两阶段压缩）
/// </summary>
public static class ApiClient
{
    public sealed class Req
    {
        public string Base { get; set; } = "";
        public string Key { get; set; } = "";
        public string Model { get; set; } = "";
        public string Wire { get; set; } = "openai-chat";
        public string System { get; set; } = "";
        public string User { get; set; } = "";
        public int TimeoutMs { get; set; } = 120000;
        /// <summary>
        /// 思考强度：off / low / high / max；空串 = 不附带任何思考参数（仅用于兼容兜底重试，业务调用不要传空）。
        /// </summary>
        public string Think { get; set; } = "off";
    }

    /// <summary>已确认「该 wire + 接口 + 模型 + 强度」不支持思考参数：后续请求直接按原样发，避免每次都先吃一个 400。</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ThinkUnsupported = new(StringComparer.Ordinal);

    /// <summary>规范化思考强度：off / low / high / max；空串保留为空（= 不附带参数，仅内部兜底用）；null / 未知值按 off 处理。</summary>
    public static string NormalizeThink(string raw)
    {
        if (raw == null) return "off";
        var s = raw.Trim().ToLowerInvariant();
        return s switch
        {
            "" => "",
            "low" => "low",
            "high" => "high",
            "max" => "max",
            _ => "off",
        };
    }

    public sealed class Res
    {
        public bool Ok { get; set; }
        public int Http { get; set; }
        public string Text { get; set; } = "";
        public string Error { get; set; } = "";
        public long Ms { get; set; }
    }

    public static async Task<Res> ChatAsync(Req r, CancellationToken ct = default)
    {
        var res = new Res();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var wire = string.IsNullOrEmpty(r.Wire) ? "openai-chat" : r.Wire;
            if (wire == "douyin-search" || wire == "douyin") return await DouyinReplyAsync(r.System, ExtractHistory(r.User), ExtractTarget(r.User), r.TimeoutMs, ct).ConfigureAwait(false);

            var baseUrl = (r.Base ?? "").Trim().TrimEnd('/');
            if (baseUrl.Length == 0) { res.Error = "没填接口地址"; return res; }
            if (string.IsNullOrWhiteSpace(r.Model)) { res.Error = "没填模型名"; return res; }

            // 思考强度：按 wire 映射成各家的思考参数；该模型此前拒绝过的直接不附带
            var think = NormalizeThink(r.Think);
            var thinkTag = wire + "|" + baseUrl + "|" + (r.Model ?? "") + "|" + think;
            bool attachThink = think.Length > 0 && !ThinkUnsupported.ContainsKey(thinkTag);

            var (url0, body0, headers) = BuildRequest(wire, baseUrl, WithThink(r, attachThink ? think : ""));
            var (code, text) = await Net.PostJsonAsync(url0, body0, headers, Math.Max(15, r.TimeoutMs / 1000), ct).ConfigureAwait(false);
            if (attachThink && (code == 400 || code == 422))
            {
                /*
                 * 兼容兜底：不少 OpenAI 兼容服务 / 老模型不认识 reasoning_effort / reasoning / output_config / thinking，
                 * 会直接回 400。去掉思考参数按原样重试一次；成功了就记住「该模型不支持这个强度」，后续请求不再附带。
                 */
                var (url2, body2, headers2) = BuildRequest(wire, baseUrl, WithThink(r, ""));
                var (code2, text2) = await Net.PostJsonAsync(url2, body2, headers2, Math.Max(15, r.TimeoutMs / 1000), ct).ConfigureAwait(false);
                if (code2 >= 200 && code2 < 300)
                {
                    ThinkUnsupported[thinkTag] = 1;
                    LogStore.Add("AI", "接口拒绝了思考强度参数（" + think + "，HTTP " + code + "），已自动去掉参数重试成功；同一模型后续不再附带（当前模型可能不支持该选项）");
                    code = code2;
                    text = text2;
                }
            }
            res.Http = code;
            if (code < 200 || code >= 300)
            {
                res.Error = "HTTP " + code + " " + Brief(text);
                return res;
            }
            var contentTypeSse = text != null && text.TrimStart().StartsWith("data:");
            var extracted = contentTypeSse ? ExtractStream(text) : Extract(text, wire);
            if (string.IsNullOrEmpty(extracted)) extracted = ExtractStream(text);
            res.Text = (extracted ?? "").Trim();
            res.Ok = res.Text.Length > 0;
            if (!res.Ok) res.Error = "回了空内容：" + Brief(text);
            return res;
        }
        catch (Exception ex)
        {
            res.Error = ex.Message;
            return res;
        }
        finally
        {
            res.Ms = sw.ElapsedMilliseconds;
        }
    }

    // ------------------------------------------------------------ 抖音 AI 反代

    private static readonly HttpClient Http = Net.Http;

    public static async Task<Res> DouyinSearchAsync(string keyword, int timeoutMs = 60000, CancellationToken ct = default)
    {
        var res = new Res();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var url = "https://so.douyin.com/aweme/v2/search/ai/stream/"
                      + "?keyword=" + Uri.EscapeDataString(keyword ?? "")
                      + "&aid=581610&version_code=32.1.0&ai_page_type=ai_chat"
                      + "&search_channel=aweme_ai_chat&search_source=ai_default_search_keyword"
                      + "&count=5&cursor=0&offset=0&token=search&device_id=7712821478274369087"
                      + "&need_integration_card=1&enable_ai_tab_new_framework=1"
                      + "&pc_ai_search_enable_rich_media=1&enable_multiple_chat_msite=1";
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(20000, timeoutMs));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", Net.UaDesktop);
            req.Headers.TryAddWithoutValidation("Referer", "https://so.douyin.com/s?keyword=" + Uri.EscapeDataString(keyword ?? "") + "&pd=ai_search");
            req.Headers.TryAddWithoutValidation("Accept", "text/event-stream,*/*");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            res.Http = (int)resp.StatusCode;
            var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (res.Http < 200 || res.Http >= 300)
            {
                res.Error = "HTTP " + res.Http + " " + Brief(body);
                return res;
            }
            res.Text = ParseDouyinSse(body);
            res.Ok = res.Text.Length > 0;
            if (!res.Ok) res.Error = "回了空内容：" + Brief(body);
            return res;
        }
        catch (Exception ex)
        {
            res.Error = ex.Message;
            return res;
        }
        finally
        {
            res.Ms = sw.ElapsedMilliseconds;
        }
    }

    /// <summary>两阶段：历史 ≥ 50 字先压成摘要；再带人设 + 摘要 + 对方那句问一条回复。</summary>
    public static async Task<Res> DouyinReplyAsync(string persona, string history, string target, int timeoutMs = 60000, CancellationToken ct = default)
    {
        history = StripUid(history ?? "");
        target = StripUid(target ?? "");
        persona = StripUid(persona ?? "");
        if (persona.Length > 240) persona = persona[..240];

        string summary = "";
        if (history.Length >= 50)
        {
            var compressKw = "把下面这段聊天记录压缩到50个字以内，概括两人的关系和聊天氛围。只输出这几个字，不要解释，不要复述对话：\n" + history;
            var s1 = await DouyinSearchAsync(compressKw, timeoutMs, ct).ConfigureAwait(false);
            if (s1.Ok && s1.Text.Length > 0)
            {
                summary = s1.Text.Replace("\n", " ").Trim();
                if (summary.Length > 50) summary = summary[..50];
            }
        }
        else if (history.Length > 0)
        {
            summary = history.Replace("\n", " ").Trim();
        }

        var kw = new StringBuilder();
        kw.Append("用下面这个人的口吻和你们之间的关系，直接回一句抖音私信。\n");
        if (persona.Length > 0) kw.Append("人设：").Append(persona).Append('\n');
        if (summary.Length > 0) kw.Append("你们之前：").Append(summary).Append('\n');
        kw.Append("对方刚说：").Append(target).Append('\n');
        kw.Append("只回这一句，别解释，别复述人设和历史。");
        return await DouyinSearchAsync(kw.ToString(), timeoutMs, ct).ConfigureAwait(false);
    }

    /// <summary>拼抖音 AI 搜索 SSE 各帧 generation_spans 的正文。</summary>
    public static string ParseDouyinSse(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder();
        var data = new StringBuilder();
        void Flush()
        {
            var payload = data.ToString().Trim();
            data.Clear();
            if (payload.Length == 0 || payload[0] != '{') return;
            try
            {
                using var doc = JsonDocument.Parse(payload);
                CollectGenerationText(doc.RootElement, sb);
            }
            catch
            {
                // 非完整 JSON：退化为原版的字符串扫描（只认 generation_spans 之后的 content）
                int g = payload.IndexOf("\"generation_spans\"", StringComparison.Ordinal);
                if (g < 0) return;
                int from = g;
                while (true)
                {
                    int ci = payload.IndexOf("\"content\"", from, StringComparison.Ordinal);
                    if (ci < 0) break;
                    var t = ExtractStringAt(payload, ci);
                    if (t.Length > 0) sb.Append(t);
                    from = ci + 9;
                }
            }
        }
        foreach (var rawLine in s.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) { Flush(); continue; }
            if (line.StartsWith("data:")) data.Append(line[5..].Trim());
        }
        Flush();
        return StripUid(sb.ToString());
    }

    private static void CollectGenerationText(JsonElement e, StringBuilder sb)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (p.Name == "generation_spans" && p.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var span in p.Value.EnumerateArray())
                    {
                        if (span.ValueKind != JsonValueKind.Object) continue;
                        if (span.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.Object
                            && t.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
                        {
                            sb.Append(c.GetString());
                        }
                    }
                }
                else
                {
                    CollectGenerationText(p.Value, sb);
                }
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray()) CollectGenerationText(item, sb);
        }
    }

    private static string StripUid(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return Regex.Replace(s, @"\d{8,}", "").Trim();
    }

    private static string ExtractHistory(string user)
    {
        if (string.IsNullOrEmpty(user)) return "";
        const string marker = "最近的聊天记录：";
        int a = user.IndexOf(marker, StringComparison.Ordinal);
        if (a < 0) return "";
        a += marker.Length;
        int b = user.IndexOf("\n对方说：", a, StringComparison.Ordinal);
        if (b < 0) return "";
        return user.Substring(a, b - a).Trim();
    }

    private static string ExtractTarget(string user)
    {
        if (string.IsNullOrEmpty(user)) return "";
        const string marker = "对方说：\n";
        int b = user.LastIndexOf(marker, StringComparison.Ordinal);
        if (b >= 0) return user[(b + marker.Length)..].Trim();
        return user.Trim();
    }

    // ------------------------------------------------------------ 三条 wire 的请求体

    private static (string Url, string Body, Dictionary<string, string> Headers) BuildRequest(string wire, string baseUrl, Req r)
    {
        var headers = new Dictionary<string, string>
        {
            ["Accept"] = "application/json",
        };
        if (wire == "anthropic-messages")
        {
            var url = baseUrl + "/messages";
            var body = AnthropicBody(r);
            if (!string.IsNullOrWhiteSpace(r.Key))
            {
                headers["x-api-key"] = r.Key.Trim();
                headers["anthropic-version"] = "2023-06-01";
            }
            return (url, body, headers);
        }
        if (wire == "openai-responses")
        {
            var url = baseUrl + "/responses";
            var body = ResponsesBody(r);
            if (!string.IsNullOrWhiteSpace(r.Key)) headers["Authorization"] = "Bearer " + r.Key.Trim();
            return (url, body, headers);
        }
        var u = baseUrl + "/chat/completions";
        var b = ChatBody(r);
        if (!string.IsNullOrWhiteSpace(r.Key)) headers["Authorization"] = "Bearer " + r.Key.Trim();
        return (u, b, headers);
    }

    private static Req WithThink(Req r, string think) => new()
    {
        Base = r.Base,
        Key = r.Key,
        Model = r.Model,
        Wire = r.Wire,
        System = r.System,
        User = r.User,
        TimeoutMs = r.TimeoutMs,
        Think = think,
    };

    public static string ChatBody(Req r)
    {
        var messages = new List<object>();
        if (!string.IsNullOrEmpty(r.System)) messages.Add(new Dictionary<string, object> { ["role"] = "system", ["content"] = r.System });
        messages.Add(new Dictionary<string, object> { ["role"] = "user", ["content"] = r.User ?? "" });
        var obj = new Dictionary<string, object>
        {
            ["model"] = r.Model,
            ["messages"] = messages,
            ["stream"] = false,
        };
        // 思考强度 → OpenAI Chat Completions 的 reasoning_effort：
        // off→none；low→low；high→high；max→xhigh（Chat Completions 没有 max，官方文档建议高一级用 xhigh）
        var think = NormalizeThink(r.Think);
        if (think.Length > 0)
        {
            obj["reasoning_effort"] = think switch
            {
                "low" => "low",
                "high" => "high",
                "max" => "xhigh",
                _ => "none",
            };
        }
        return JsonSerializer.Serialize(obj);
    }

    public static string AnthropicBody(Req r)
    {
        var think = NormalizeThink(r.Think);
        // 高 effort 会把 max_tokens 大量花在思考上：给思考 + 回答留足空间（off/low 保持原 4096）
        int maxTokens = think == "max" ? 16384 : think == "high" ? 8192 : 4096;
        var obj = new Dictionary<string, object>
        {
            ["model"] = r.Model,
            ["max_tokens"] = maxTokens,
            ["messages"] = new List<object> { new Dictionary<string, object> { ["role"] = "user", ["content"] = r.User ?? "" } },
        };
        if (!string.IsNullOrEmpty(r.System)) obj["system"] = r.System;
        if (think == "off")
        {
            // 显式关闭思考；部分始终开启自适应思考的模型会 400，由 ChatAsync 去参数重试兜底
            obj["thinking"] = new Dictionary<string, object> { ["type"] = "disabled" };
        }
        else if (think.Length > 0)
        {
            // low / high / max 直接对应 output_config.effort（Anthropic 官方推荐的思考深度控制）
            obj["output_config"] = new Dictionary<string, object> { ["effort"] = think };
        }
        return JsonSerializer.Serialize(obj);
    }

    public static string ResponsesBody(Req r)
    {
        object input;
        if (!string.IsNullOrEmpty(r.System))
        {
            input = new List<object>
            {
                new Dictionary<string, object> { ["role"] = "system", ["content"] = r.System },
                new Dictionary<string, object> { ["role"] = "user", ["content"] = r.User ?? "" },
            };
        }
        else
        {
            input = r.User ?? "";
        }
        var obj = new Dictionary<string, object>
        {
            ["model"] = r.Model,
            ["input"] = input,
            ["stream"] = false,
        };
        // 思考强度 → Responses API 的 reasoning.effort：off→none；low/high/max 同名直传
        var think = NormalizeThink(r.Think);
        if (think.Length > 0)
        {
            obj["reasoning"] = new Dictionary<string, object>
            {
                ["effort"] = think switch
                {
                    "low" => "low",
                    "high" => "high",
                    "max" => "max",
                    _ => "none",
                },
            };
        }
        return JsonSerializer.Serialize(obj);
    }

    // ------------------------------------------------------------ 回包解析

    public static string Extract(string json, string wire)
    {
        if (string.IsNullOrWhiteSpace(json)) return "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (wire == "anthropic-messages")
            {
                if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                {
                    var sb = new StringBuilder();
                    foreach (var block in content.EnumerateArray())
                    {
                        if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var t) && t.GetString() == "text"
                            && block.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                            sb.Append(tx.GetString());
                    }
                    return sb.ToString();
                }
                return "";
            }
            if (wire == "openai-responses")
            {
                if (root.TryGetProperty("output_text", out var ot) && ot.ValueKind == JsonValueKind.String) return ot.GetString();
                if (root.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array)
                {
                    var sb = new StringBuilder();
                    foreach (var item in output.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        if (item.TryGetProperty("content", out var cc) && cc.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var block in cc.EnumerateArray())
                            {
                                if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                                    sb.Append(tx.GetString());
                            }
                        }
                    }
                    return sb.ToString();
                }
                return "";
            }
            // openai-chat
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var c0 = choices[0];
                if (c0.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object
                    && msg.TryGetProperty("content", out var content))
                {
                    if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
                    if (content.ValueKind == JsonValueKind.Array)
                    {
                        var sb = new StringBuilder();
                        foreach (var block in content.EnumerateArray())
                        {
                            if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                                sb.Append(tx.GetString());
                        }
                        return sb.ToString();
                    }
                }
                if (c0.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String) return text.GetString();
            }
            if (root.TryGetProperty("error", out var err))
                return "";
        }
        catch
        {
            // JSON 不完整时退化为字符串扫描
            int ci = json.IndexOf("\"choices\"", StringComparison.Ordinal);
            if (ci >= 0)
            {
                int co = json.IndexOf("\"content\"", ci, StringComparison.Ordinal);
                if (co >= 0) return ExtractStringAt(json, co);
            }
        }
        return "";
    }

    /// <summary>解析 SSE 正文（openai-chat 的 delta.content / anthropic 的 text_delta / responses 的 output_text.delta）。</summary>
    public static string ExtractStream(string sse)
    {
        if (string.IsNullOrEmpty(sse)) return "";
        var sb = new StringBuilder();
        foreach (var rawLine in sse.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("data:")) continue;
            var payload = line[5..].Trim();
            if (payload.Length == 0 || payload == "[DONE]" || payload[0] != '{') continue;
            try
            {
                using var doc = JsonDocument.Parse(payload);
                var root = doc.RootElement;
                // openai-chat: choices[0].delta.content
                if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                {
                    var c0 = choices[0];
                    if (c0.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object
                        && delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                    {
                        sb.Append(content.GetString());
                        continue;
                    }
                }
                // anthropic: {"type":"content_block_delta","delta":{"type":"text_delta","text":"..."}}
                if (root.TryGetProperty("delta", out var d2) && d2.ValueKind == JsonValueKind.Object)
                {
                    if (d2.TryGetProperty("text", out var dt) && dt.ValueKind == JsonValueKind.String)
                    {
                        sb.Append(dt.GetString());
                        continue;
                    }
                    if (d2.TryGetProperty("content", out var dc) && dc.ValueKind == JsonValueKind.String)
                    {
                        sb.Append(dc.GetString());
                        continue;
                    }
                }
                // responses: {"type":"response.output_text.delta","delta":"..."}
                if (root.TryGetProperty("delta", out var d3) && d3.ValueKind == JsonValueKind.String)
                {
                    sb.Append(d3.GetString());
                    continue;
                }
                // responses 完结帧：response.output[].content[].text
                if (root.TryGetProperty("response", out var resp))
                {
                    var finalText = Extract(resp.GetRawText(), "openai-responses");
                    if (finalText.Length > 0 && sb.Length == 0) sb.Append(finalText);
                }
            }
            catch
            {
                // 单帧坏了就跳过，不影响其它帧
            }
        }
        return sb.ToString();
    }

    private static string ExtractStringAt(string s, int keyQuote)
    {
        int colon = s.IndexOf(':', keyQuote);
        if (colon < 0) return "";
        int i = colon + 1;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        if (i >= s.Length || s[i] != '"') return "";
        i++;
        var sb = new StringBuilder();
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                char n = s[i + 1];
                if (n == 'n') sb.Append('\n');
                else if (n == 't') sb.Append('\t');
                else if (n == 'r') sb.Append('\r');
                else if (n == 'u' && i + 5 < s.Length && int.TryParse(s.AsSpan(i + 2, 4), System.Globalization.NumberStyles.HexNumber, null, out var code))
                {
                    sb.Append((char)code);
                    i += 6;
                    continue;
                }
                else sb.Append(n);
                i += 2;
                continue;
            }
            if (c == '"') break;
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static string Brief(string s)
    {
        if (s == null) return "";
        s = s.Replace("\r", " ").Replace("\n", " ");
        return s.Length > 300 ? s[..300] + "…" : s;
    }
}
