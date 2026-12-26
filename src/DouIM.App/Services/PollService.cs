using DouIM.Core.Ai;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;

namespace DouIM.App.Services;

/// <summary>
/// 唯一轮询循环（全局流 cmd 12048 只能由一个循环消费，避免双游标互抢）：
///   - 默认：主窗口活跃 2s / 静默 4.5s；
///   - AI 引擎运行：busy 700ms / idle 2500ms；
///   - 每 6 轮刷新一次会话列表（cmd 2006）；
///   - 新消息先交给上层落盘/刷新 UI，再交给 AutoReply 处理指令与代聊。
/// </summary>
public sealed class PollService
{
    private readonly ConfigStore _store;
    private readonly ImClient _im;
    private readonly AutoReply _engine;
    private readonly Action<List<Msg>> _onMessages;
    private readonly Action<List<Conv>> _onConvs;
    private readonly Func<bool> _isForeground;

    private CancellationTokenSource _cts;
    private Task _task;
    private int _tick;

    public event Action<string> OnStatus;
    public int TickCount => _tick;
    public bool Running => _task != null && !_task.IsCompleted;

    public PollService(ConfigStore store, ImClient im, AutoReply engine,
        Action<List<Msg>> onMessages, Action<List<Conv>> onConvs, Func<bool> isForeground)
    {
        _store = store;
        _im = im;
        _engine = engine;
        _onMessages = onMessages;
        _onConvs = onConvs;
        _isForeground = isForeground;
    }

    public void Start()
    {
        if (Running) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _task = Task.Run(() => LoopAsync(ct), ct);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
    }

    /// <summary>立即触发一次会话列表刷新（例如用户点「刷新会话」）。</summary>
    public void RequestConvRefresh() => Interlocked.Exchange(ref _forceConvRefresh, 1);
    private int _forceConvRefresh;

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            int delay = 1000;
            try
            {
                var cfg = _store.Config;
                if (_im.Token.Length == 0 || _im.DeviceId.Length == 0)
                {
                    delay = 1500;
                }
                else
                {
                    _tick++;
                    var msgs = await _im.FetchAllMessagesAsync(_im.MsgInbox, false).ConfigureAwait(false);
                    if (msgs.Count > 0)
                    {
                        try { _onMessages?.Invoke(msgs); } catch { }
                        if (cfg.AiEnabled && _engine.IsRunning)
                        {
                            try { await _engine.HandleBatchAsync(msgs, ct).ConfigureAwait(false); } catch { }
                        }
                    }

                    bool force = Interlocked.Exchange(ref _forceConvRefresh, 0) == 1;
                    if (_tick == 1 || force || _tick % 6 == 0)
                    {
                        var convs = await _im.ListConversationsAsync().ConfigureAwait(false);
                        if (convs.Count > 0)
                        {
                            try { _onConvs?.Invoke(convs); } catch { }
                        }
                        OnStatus?.Invoke("会话刷新：" + convs.Count + " 个 · 本轮流 " + DouIM.Core.Protocol.ImClient.NetSummary());
                    }

                    if (cfg.AiEnabled && _engine.IsRunning)
                        delay = _engine.IsHot ? 700 : 2500;
                    else
                        delay = _isForeground() ? Math.Max(1000, cfg.PollActiveMs) : Math.Max(1500, cfg.PollIdleMs);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                OnStatus?.Invoke("轮询异常：" + ex.Message);
                delay = 3000;
            }
            try { await Task.Delay(delay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }
}
