using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DouIM.Core.Auth;
using DouIM.Core.Profile;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DouIM.App.Views;

public sealed class LoginResult
{
    public string Cookie { get; set; } = "";
    public string Token { get; set; } = "";
    public string Uid { get; set; } = "";
    public string TokenSource { get; set; } = "sessionid";
    public string Nickname { get; set; } = "";
    public string DouyinId { get; set; } = "";
    public string Avatar { get; set; } = "";
}

public partial class LoginView : UserControl
{
    public event Action<LoginResult> LoggedIn;
    private string _dataDir = "";
    private bool _webTried, _webReady;

    public LoginView()
    {
        InitializeComponent();
    }

    public void SetDataDir(string dir) => _dataDir = dir;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _ = EnsureWebAsync();
    }

    private async Task EnsureWebAsync()
    {
        if (_webTried) return;
        _webTried = true;
        try
        {
            var udf = Path.Combine(string.IsNullOrEmpty(_dataDir) ? Path.GetTempPath() : _dataDir, "webview2");
            Web.CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = udf };
            await Web.EnsureCoreWebView2Async();
            _webReady = true;
            Web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            Web.CoreWebView2.Navigate("https://www.douyin.com/");
            TxtStatus.Text = "请用抖音 App 扫码登录；页面加载完成后点「读取 Cookie 并登录」";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "WebView2 不可用：" + ex.Message + "（请改用右侧粘贴 Cookie）";
        }
    }

    private void OnOpenHome(object sender, RoutedEventArgs e)
    {
        if (_webReady) Web.CoreWebView2.Navigate("https://www.douyin.com/");
        else _ = EnsureWebAsync();
    }

    private void OnReload(object sender, RoutedEventArgs e)
    {
        if (_webReady)
        {
            if (string.IsNullOrEmpty(Web.Source?.AbsoluteUri) || Web.Source.AbsoluteUri == "about:blank")
                Web.CoreWebView2.Navigate("https://www.douyin.com/");
            else
                Web.Reload();
        }
        else _ = EnsureWebAsync();
    }

    private void SetStatus(string s)
    {
        TxtStatus.Text = s;
        TxtPasteStatus.Text = s;
    }

    // ------------------------------------------------------------ 方式一：WebView2 扫码

    private async void OnGrabLogin(object sender, RoutedEventArgs e)
    {
        if (!_webReady)
        {
            SetStatus("WebView2 尚未就绪，请等待页面加载或用右侧粘贴 Cookie");
            return;
        }
        try
        {
            BtnGrab.IsEnabled = false;
            SetStatus("正在读取 Cookie…");
            var cookies = await Web.CoreWebView2.CookieManager.GetCookiesAsync("https://www.douyin.com");
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in cookies)
            {
                if (string.IsNullOrEmpty(c.Name)) continue;
                if (!dict.ContainsKey(c.Name) || string.IsNullOrEmpty(dict[c.Name])) dict[c.Name] = c.Value ?? "";
            }
            var cookie = CookieStore.Join(dict);
            if (!CookieStore.HasSession(cookie))
            {
                SetStatus("没有读到 sessionid：请先在页面里扫码登录抖音网页版，登录后再点一次");
                return;
            }
            SetStatus("已拿到 Cookie，正在页面里抓取 im token 与 uid…");

            string token = "", uid = "";
            try
            {
                await Web.CoreWebView2.ExecuteScriptAsync(ImTokenHelper.StartGrabJs);
                for (int i = 0; i < 25; i++)
                {
                    await Task.Delay(400);
                    var raw = await Web.CoreWebView2.ExecuteScriptAsync(ImTokenHelper.ReadGrabJs);
                    if (string.IsNullOrEmpty(raw) || raw == "\"\"") continue;
                    string inner = raw;
                    try { inner = JsonSerializer.Deserialize<string>(raw) ?? ""; } catch { }
                    if (string.IsNullOrEmpty(inner)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(inner);
                        var r = doc.RootElement;
                        if (r.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String) token = t.GetString() ?? "";
                        if (r.TryGetProperty("uid", out var u) && u.ValueKind == JsonValueKind.String) uid = u.GetString() ?? "";
                        if (r.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.True) break;
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                DouIM.Core.LogStore.Add("Login", "页面抓取 token 失败（改用 sessionid 兜底）: " + ex.Message);
            }

            SetStatus("正在确认账号资料…");
            var self = await ProfileApi.FetchSelfAsync(cookie);
            if (string.IsNullOrEmpty(uid) && self.Uid > 0) uid = self.Uid.ToString();
            if (string.IsNullOrEmpty(uid))
            {
                SetStatus("没拿到 uid：请在右侧「uid」框填写你的数字 uid 后，用粘贴 Cookie 方式登录");
                TxtCookie.Text = cookie;
                return;
            }
            var tokenSource = string.IsNullOrWhiteSpace(token) ? "sessionid" : "page";
            var finalToken = ImTokenHelper.ResolveToken(token, cookie);
            LoggedIn?.Invoke(new LoginResult
            {
                Cookie = cookie,
                Token = finalToken,
                Uid = uid,
                TokenSource = tokenSource,
                Nickname = self.Nickname,
                DouyinId = self.UniqueId,
                Avatar = self.Avatar,
            });
        }
        catch (Exception ex)
        {
            SetStatus("读取失败：" + ex.Message);
        }
        finally
        {
            BtnGrab.IsEnabled = true;
        }
    }

    // ------------------------------------------------------------ 方式二：粘贴 Cookie

    private async void OnPasteLogin(object sender, RoutedEventArgs e)
    {
        try
        {
            var cookie = CookieStore.Normalize(TxtCookie.Text);
            if (!CookieStore.HasSession(cookie))
            {
                TxtPasteStatus.Text = "Cookie 不完整：至少需要 sessionid（32 位左右）";
                return;
            }
            TxtPasteStatus.Text = "正在用 Cookie 获取账号资料…";
            var self = await ProfileApi.FetchSelfAsync(cookie);
            var uid = self.Uid > 0 ? self.Uid.ToString() : (TxtUid.Text ?? "").Trim();
            if (uid.Length == 0 || !long.TryParse(uid, out _))
            {
                TxtPasteStatus.Text = "Cookie 有效但拿不到 uid：请在上面的 uid 输入框填写数字 uid 后再试";
                return;
            }
            var sid = CookieStore.SessionId(cookie);
            LoggedIn?.Invoke(new LoginResult
            {
                Cookie = cookie,
                Token = sid,
                Uid = uid,
                TokenSource = "sessionid",
                Nickname = self.Nickname,
                DouyinId = self.UniqueId,
                Avatar = self.Avatar,
            });
        }
        catch (Exception ex)
        {
            TxtPasteStatus.Text = "登录失败：" + ex.Message;
        }
    }
}
