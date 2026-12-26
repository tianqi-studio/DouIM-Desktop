namespace DouIM.Core.Auth;

/// <summary>
/// WebView2 扫码登录后，在页面上下文里抓取 im token 与 uid 的注入脚本。
/// 逐句照抄原版 LoginActivity.grabToken（四级兜底：模块 199927 → 模块 599090.v_ → ImSdk 缓存 → sessionid）。
/// 结果写到 window.__douimGrab，再用 <see cref="ReadGrabJs"/> 轮询读取，避开 ExecuteScriptAsync 对 Promise 的不确定性。
/// </summary>
public static class ImTokenHelper
{
    public const string ReadGrabJs = "(window.__douimGrab && window.__douimGrab.done) ? JSON.stringify(window.__douimGrab) : ''";

    public const string DoneProbeJs = "window.__douimGrab ? window.__douimGrab.done : false";

    public const string StartGrabJs = """
(function(){
  window.__douimGrab = {token:'',uid:'',raw:'',src:'',done:false};
  try{
    if(!window.__miraReq){
      self.webpackChunkdouyin_web.push([[Math.random().toString(36).slice(2)],{},function(r){window.__miraReq=r;}]);
    }
  }catch(e){}
  (async function(){
    var out = window.__douimGrab;
    var req = window.__miraReq;
    try{
      if(typeof req === 'function'){
        try{
          var m = req('199927');
          if(m && typeof m.fetchUserFeedbackOnlineImToken === 'function'){
            var r = await m.fetchUserFeedbackOnlineImToken({appId:6383, channel:'channel_pc_web'});
            var d = (r && r.data) || {};
            if(d.token){ out.token = d.token; out.src = 'im/token'; }
            out.raw = JSON.stringify(r).slice(0,300);
          } else { out.raw = '199927 无该导出'; }
        }catch(e){ out.raw = 'imtokenErr:' + ('' + e); }
      }
    }catch(e){}
    if(!out.token && typeof req === 'function'){
      try{
        var m2 = req('599090');
        if(m2 && typeof m2.v_ === 'function'){
          var r2 = await m2.v_('/aweme/v1/web/im/token/', {device_platform:'webapp',aid:6383,channel:'channel_pc_web',app_id:6383}, {}, {});
          var d2 = (r2 && r2.data) || {};
          if(d2.token){ out.token = d2.token; out.src = 'v_'; }
          out.raw = out.raw + ' | v_:' + JSON.stringify(r2).slice(0,200);
        }
      }catch(e){}
    }
    if(!out.token && typeof req === 'function'){
      try{
        var S = req('232543').ImSdk;
        var inst = S && (S.bytedIMInstance || (S.bytedIMInstanceDeferred && S.bytedIMInstanceDeferred.value));
        if(inst && inst.option && inst.option.token){ out.token = inst.option.token; out.src = 'ImSdk'; }
        if(inst && inst.ctx && inst.ctx.cachedToken){ out.token = inst.ctx.cachedToken; out.src = 'ImSdk.cache'; }
      }catch(e){}
    }
    try{
      var p = await fetch('/aweme/v1/web/user/profile/self/?aid=6383&device_platform=webapp', {credentials:'include'});
      var pj = await p.json();
      if(pj && pj.user && pj.user.uid){ out.uid = '' + pj.user.uid; }
      else { out.raw = out.raw + ' | login_status:' + (pj && pj.status_code) + ' ' + (pj && pj.status_msg || ''); }
    }catch(e){}
    out.done = true;
  })();
})();
""";

    /// <summary>根据返回数据得到最终 token；页面没抓到就用 sessionid 兜底（原版四级兜底的第四级）。</summary>
    public static string ResolveToken(string tokenFromPage, string cookie)
    {
        if (!string.IsNullOrWhiteSpace(tokenFromPage)) return tokenFromPage.Trim();
        return CookieStore.SessionId(cookie);
    }
}
