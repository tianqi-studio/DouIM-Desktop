using System.Collections.Concurrent;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;

namespace DouIM.Core.Profile;

/// <summary>
/// 会话资料补全（对应原版 ImClient.fillAllNames + fillPeerSec + hydrateConvAvatars + fillNicknames）：
///
/// 为什么需要：cmd 2006 会话列表对单聊基本只给 conversation_id / toUserId / 最后一条消息，
/// 昵称和头像经常是空的（群聊才带 core_info.icon）。不补这几步，私聊列表就只剩一串 uid 数字 + 灰头像。
///
/// 私聊补全顺序（与原版一致）：
///   1) cmd 901 get_core_info        → 备注名 / 建会话时间；
///   2) cmd 605 participants_list    → 对方 sec_uid 与 Participant.40 头像；
///   3) App profile/other（uid+sec） → 昵称 + 头像；
///   4) cmd 2015 profile/get_info    → 昵称 + 头像（protrait）；
///   5) Web profile/other            → avatar_larger / 昵称；
///   6) Web im/user/info（按 sec_uid）→ 昵称兜底。
/// 群聊：缺 icon / owner / create_time 时补一遍 cmd 901。
///
/// 补到的结果原地写回 Conv，并通过 Updated 通知上层落盘 + 刷新界面。
/// 失败后同一会话冷却 3 分钟再重试；成功的不再满足 Needs，不会重复打接口。
/// </summary>
public sealed class ConvEnricher
{
    private readonly ImClient _im;
    private readonly ConcurrentDictionary<string, long> _tried = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _running = new(StringComparer.Ordinal);
    private static readonly long RetryMs = 3 * 60 * 1000;

    public int MaxParallel { get; set; } = 3;

    /// <summary>会话资料有更新（可能发生在后台线程；参数为发生变化的会话）。</summary>
    public event Action<Conv> Updated;

    public ConvEnricher(ImClient im)
    {
        _im = im ?? throw new ArgumentNullException(nameof(im));
    }

    /// <summary>这个会话是否还缺昵称/头像，需要补全。</summary>
    public static bool Needs(Conv cv)
    {
        if (cv == null || cv.Archived || string.IsNullOrEmpty(cv.ConversationId)) return false;
        if (cv.Type == 2)
            return string.IsNullOrEmpty(cv.Avatar) || cv.CreateTime <= 0 || cv.OwnerUid <= 0;
        if (cv.Type != 1) return false;
        return Conv.IsPlaceholderName(cv.Name, cv.ToUserId) || string.IsNullOrEmpty(cv.Avatar);
    }

    public async Task EnrichAsync(IEnumerable<Conv> convs, CancellationToken ct = default)
    {
        if (convs == null) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var todo = new List<Conv>();
        foreach (var cv in convs)
        {
            if (!Needs(cv)) continue;
            if (_tried.TryGetValue(cv.ConversationId, out var at) && now - at < RetryMs) continue;
            todo.Add(cv);
        }
        if (todo.Count == 0) return;

        using var gate = new SemaphoreSlim(Math.Max(1, MaxParallel), Math.Max(1, MaxParallel));
        var tasks = new List<Task>(todo.Count);
        foreach (var cv in todo)
        {
            if (ct.IsCancellationRequested) break;
            tasks.Add(RunOneAsync(cv, gate, ct));
        }
        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }

    private async Task RunOneAsync(Conv cv, SemaphoreSlim gate, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_running.TryAdd(cv.ConversationId, 1)) return;
            bool changed;
            try
            {
                changed = await EnrichOneAsync(cv, ct).ConfigureAwait(false);
            }
            finally
            {
                _running.TryRemove(cv.ConversationId, out _);
            }
            if (changed) Updated?.Invoke(cv);
            if (Needs(cv)) _tried[cv.ConversationId] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            else _tried.TryRemove(cv.ConversationId, out _);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _tried[cv.ConversationId] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            LogStore.Add("Enrich", "补全会话失败 " + cv.ConversationId + ": " + ex.Message);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<bool> EnrichOneAsync(Conv cv, CancellationToken ct)
    {
        bool changed = false;
        if (cv.Type == 2)
        {
            if (!string.IsNullOrEmpty(cv.Avatar) && cv.CreateTime > 0 && cv.OwnerUid > 0) return false;
            var core = await _im.FetchCoreInfoAsync(cv, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(core.Icon) && string.IsNullOrEmpty(cv.Avatar)) { cv.Avatar = core.Icon; changed = true; }
            if (!string.IsNullOrEmpty(core.Name) && !Conv.IsPlaceholderName(core.Name))
            {
                if (string.IsNullOrEmpty(cv.GroupName) || Conv.IsPlaceholderName(cv.GroupName)) { cv.GroupName = core.Name; changed = true; }
                if (string.IsNullOrEmpty(cv.Name)) cv.Name = core.Name;
            }
            if (core.CreateTime > 0 && cv.CreateTime <= 0) { cv.CreateTime = core.CreateTime; changed = true; }
            if (core.OwnerUid > 0 && cv.OwnerUid <= 0) { cv.OwnerUid = core.OwnerUid; changed = true; }
            if (!string.IsNullOrEmpty(core.SecConvId) && string.IsNullOrEmpty(cv.SecConvId)) cv.SecConvId = core.SecConvId;
            return changed;
        }

        if (cv.Type != 1) return false;
        cv.ResolvePeer(_im.SelfUid);
        long uid = cv.ToUserId;
        if (uid <= 0) return false;

        bool needName = Conv.IsPlaceholderName(cv.Name, uid);
        bool needAvatar = string.IsNullOrEmpty(cv.Avatar);

        // ① cmd 901：单聊备注名（很多账号的 core_info.name 是空的，拿不到就走后面几步）
        if (needName)
        {
            var core = await _im.FetchCoreInfoAsync(cv, ct).ConfigureAwait(false);
            var nm = ImClient.CleanName(core.Name);
            if (string.IsNullOrEmpty(nm) || Conv.IsPlaceholderName(nm, uid)) nm = ImClient.CleanName(core.Desc);
            if (!string.IsNullOrEmpty(nm) && !Conv.IsPlaceholderName(nm, uid))
            {
                cv.Name = nm;
                Archive.SaveName(uid.ToString(), nm);
                needName = false;
                changed = true;
            }
            if (core.CreateTime > 0 && cv.CreateTime <= 0) cv.CreateTime = core.CreateTime;
        }

        // ② cmd 605：单聊对方的 sec_uid 与头像（Participant.40）
        if ((string.IsNullOrEmpty(cv.SecUid) || needAvatar) && !ct.IsCancellationRequested)
        {
            var members = await _im.FetchMembersAsync(cv, 2).ConfigureAwait(false);
            // 优先按 conversation_id 解出来的对方 uid 匹配；否则退回「不是我自己」的那个
            var peer = members.FirstOrDefault(m => m.Uid == uid)
                       ?? members.FirstOrDefault(m => m.Uid != _im.SelfUid && m.Uid != 0)
                       ?? members.FirstOrDefault();
            if (peer != null)
            {
                if (string.IsNullOrEmpty(cv.SecUid) && !string.IsNullOrEmpty(peer.SecUid))
                {
                    cv.SecUid = peer.SecUid;
                    changed = true;
                }
                if (needAvatar && !string.IsNullOrEmpty(peer.Avatar) && peer.Avatar.StartsWith("http"))
                {
                    cv.Avatar = peer.Avatar;
                    needAvatar = false;
                    changed = true;
                }
            }
        }

        // ③ App profile/other（必须 uid + sec_uid；老号 / sec_uid 不同步时可能空回包）
        if ((needAvatar || needName) && !ct.IsCancellationRequested)
        {
            try
            {
                var pi = await ProfileApi.PeerInfoAsync(uid, cv.SecUid, _im.Cookie, false).ConfigureAwait(false);
                if (pi != null)
                {
                    if (needAvatar && !string.IsNullOrEmpty(pi.Avatar) && pi.Avatar.StartsWith("http"))
                    {
                        cv.Avatar = pi.Avatar;
                        needAvatar = false;
                        changed = true;
                    }
                    if (needName && !string.IsNullOrEmpty(pi.Nickname) && !Conv.IsPlaceholderName(pi.Nickname, uid))
                    {
                        cv.Name = pi.Nickname.Trim();
                        Archive.SaveName(uid.ToString(), cv.Name);
                        needName = false;
                        changed = true;
                    }
                    if (string.IsNullOrEmpty(cv.SecUid) && !string.IsNullOrEmpty(pi.SecUid))
                    {
                        cv.SecUid = pi.SecUid;
                        changed = true;
                    }
                }
            }
            catch { }
        }

        // ④ cmd 2015 profile/get_info
        if ((needAvatar || needName) && !ct.IsCancellationRequested)
        {
            try
            {
                var (nick, av) = await _im.FetchProfileInfoAsync(uid).ConfigureAwait(false);
                if (needAvatar && !string.IsNullOrEmpty(av) && av.StartsWith("http"))
                {
                    cv.Avatar = av;
                    needAvatar = false;
                    changed = true;
                }
                if (needName && !string.IsNullOrEmpty(nick))
                {
                    var nm = ImClient.CleanName(nick);
                    if (!Conv.IsPlaceholderName(nm, uid))
                    {
                        cv.Name = nm;
                        Archive.SaveName(uid.ToString(), nm);
                        needName = false;
                        changed = true;
                    }
                }
            }
            catch { }
        }

        // ⑤ Web profile/other：实测 App 端两条都可能空回包，Web 端还在给 avatar_larger.url_list
        if ((needAvatar || needName) && !ct.IsCancellationRequested)
        {
            try
            {
                var web = await ProfileApi.GetProfileWebAsync(uid, cv.SecUid, _im.Cookie).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(web))
                {
                    var wi = ProfileApi.ParsePeerJson(web, true);
                    if (needAvatar && !string.IsNullOrEmpty(wi.Avatar) && wi.Avatar.StartsWith("http"))
                    {
                        cv.Avatar = wi.Avatar;
                        needAvatar = false;
                        changed = true;
                    }
                    if (needName && !string.IsNullOrEmpty(wi.Nickname))
                    {
                        var nm = ImClient.CleanName(wi.Nickname);
                        if (!Conv.IsPlaceholderName(nm, uid))
                        {
                            cv.Name = nm;
                            Archive.SaveName(uid.ToString(), nm);
                            needName = false;
                            changed = true;
                        }
                    }
                }
            }
            catch { }
        }

        // ⑥ Web im/user/info（按 sec_uid 查昵称）
        if (needName && !string.IsNullOrEmpty(cv.SecUid) && !ct.IsCancellationRequested)
        {
            try
            {
                var map = await _im.FetchNicknamesWebAsync(new[] { cv.SecUid }, ct).ConfigureAwait(false);
                if (map.TryGetValue(cv.SecUid, out var nick) && !string.IsNullOrEmpty(nick))
                {
                    var nm = ImClient.CleanName(nick);
                    if (!Conv.IsPlaceholderName(nm, uid))
                    {
                        cv.Name = nm;
                        Archive.SaveName(uid.ToString(), nm);
                        needName = false;
                        changed = true;
                    }
                }
            }
            catch { }
        }

        return changed;
    }
}
