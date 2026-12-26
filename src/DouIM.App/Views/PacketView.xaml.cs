using System.Windows;
using System.Windows.Controls;
using DouIM.App.Services;
using DouIM.Core.Ai;
using DouIM.Core;
using DouIM.Core.Cards;
using DouIM.Core.Protocol;
using DouIM.Core.Storage;
using CardsLib = DouIM.Core.Cards.Cards;

namespace DouIM.App.Views;

public partial class PacketView : UserControl
{
    public ConfigStore Store { get; set; }
    public ImClient Im { get; set; }
    public AutoReply Engine { get; set; }

    private List<Conv> _convs = new();
    private bool _ready;

    private sealed class ConvChoice
    {
        public Conv Cv { get; }
        public ConvChoice(Conv cv) { Cv = cv; }
        public override string ToString() => Cv.Pretty();
    }

    public PacketView()
    {
        InitializeComponent();
        var names = new List<string> { "【自定义手写 JSON】" };
        names.AddRange(CardsLib.PresetNames);
        CmbPreset.ItemsSource = names;
        CmbPreset.SelectedIndex = 1; // 默认「文本 msg=7」
        _ready = true;
        ApplyPreset(0, true);
    }

    public void SetConvs(IEnumerable<Conv> convs)
    {
        var cfg = Store?.Config;
        var keepId = (CmbConv.SelectedItem as ConvChoice)?.Cv.ConversationId;
        _convs = convs.Where(c => cfg == null || (!cfg.IsHidden(c.ConversationId) && !cfg.IsBlack(c.ConversationId))).ToList();
        CmbConv.ItemsSource = _convs.Select(c => new ConvChoice(c)).ToList();
        if (keepId != null)
        {
            for (int i = 0; i < CmbConv.Items.Count; i++)
            {
                if (((ConvChoice)CmbConv.Items[i]).Cv.ConversationId == keepId) { CmbConv.SelectedIndex = i; break; }
            }
        }
        if (CmbConv.SelectedIndex < 0 && CmbConv.Items.Count > 0) CmbConv.SelectedIndex = 0;
    }

    public void SelectConv(string convId)
    {
        for (int i = 0; i < CmbConv.Items.Count; i++)
        {
            if (((ConvChoice)CmbConv.Items[i]).Cv.ConversationId == convId) { CmbConv.SelectedIndex = i; break; }
        }
    }

    private bool IsCustom => CmbPreset.SelectedIndex <= 0;

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (IsCustom)
        {
            TxtHint1.Text = "参数1 不用填";
            TxtHint2.Text = "参数2 不用填";
            TxtA1.IsEnabled = false;
            TxtA2.IsEnabled = false;
            TxtNote.Text = "手写模式：在「消息内容」里填完整 JSON，msg_type 可留空（按 aweType/字段自动推断，认不出按 7 文本）。";
            TxtMsgType.IsEnabled = true;
            TxtMsgType.Text = "";
            return;
        }
        TxtA1.IsEnabled = true;
        TxtA2.IsEnabled = true;
        TxtMsgType.IsEnabled = false;
        ApplyPreset(CmbPreset.SelectedIndex - 1, false);
    }

    private void ApplyPreset(int idx, bool initial)
    {
        if (idx < 0 || idx >= CardsLib.Presets.Length) return;
        var p = CardsLib.Presets[idx];
        TxtHint1.Text = "参数1：" + p.Hint1;
        TxtHint2.Text = "参数2：" + p.Hint2;
        TxtA1.Text = p.Example1;
        TxtA2.Text = p.Example2;
        TxtNote.Text = p.Note + "  ·  示例消息：" + (p.ExampleMsg.Length > 0 ? p.ExampleMsg : "（无）");
        TxtMsg.Text = p.ExampleMsg;
        TxtMsgType.Text = p.MessageType.ToString();
        TxtMsgType.IsEnabled = false;
        if (initial) TxtPreview.Text = "";
        TxtResult.Text = "";
    }

    private void OnFillExample(object sender, RoutedEventArgs e)
    {
        if (IsCustom)
        {
            TxtMsg.Text = "{\"aweType\":2502,\"uid\":\"1428992248785912\",\"name\":\"一个朋友\"}";
            TxtMsgType.Text = "";
            return;
        }
        ApplyPreset(CmbPreset.SelectedIndex - 1, false);
    }

    private (string Content, int Type, string Desc) BuildPayload()
    {
        if (IsCustom)
        {
            var content = (TxtMsg.Text ?? "").Trim();
            if (content.Length == 0) content = "{}";
            int type = 0;
            int.TryParse((TxtMsgType.Text ?? "").Trim(), out type);
            string desc = "手写内容";
            if (type <= 0)
            {
                type = Packet.PickMsgType(content);
                desc = type > 0 ? "按字段推断" : "没认出来，当文本发";
                if (type <= 0) type = CardsLib.MsgText;
            }
            return (content, type, desc);
        }
        var i = CmbPreset.SelectedIndex - 1;
        var card = CardsLib.FromPreset(i, TxtMsg.Text, TxtA1.Text, TxtA2.Text);
        return (card.Content, card.MessageType, card.Name);
    }

    private void OnPreview(object sender, RoutedEventArgs e)
    {
        var (content, type, desc) = BuildPayload();
        TxtPreview.Text = "msg_type=" + type + "  （" + desc + "）\n" + content;
    }

    private void OnSend(object sender, RoutedEventArgs e)
    {
        _ = SendAsync();
    }

    private async Task SendAsync()
    {
        if (Im == null || Store == null) return;
        var choice = CmbConv.SelectedItem as ConvChoice;
        if (choice == null) { TxtResult.Text = "请先选择目标会话（没有会话请先到「会话」页刷新）"; return; }
        var (content, type, desc) = BuildPayload();
        if (content.Length == 0) { TxtResult.Text = "内容为空"; return; }
        long refId = 0;
        long.TryParse((TxtRefId.Text ?? "").Trim(), out refId);
        var refText = (TxtRefText.Text ?? "").Trim();
        TxtPreview.Text = "msg_type=" + type + "  （" + desc + "）\n" + content;
        TxtResult.Text = "发送中…";
        try
        {
            var sr = await SendHelper.SendAsync(Im, choice.Cv, content, type, refId, type, refText, "");
            if (sr.Ok)
            {
                TxtResult.Text = "发送成功：msgId=" + sr.ServerMsgId + "  msg_type=" + type + (refId > 0 ? "  引用=" + refId : "");
                LogStore.Add("Packet", "发送成功 msg_type=" + type + " → " + choice.Cv.DisplayName() + " msgId=" + sr.ServerMsgId);
            }
            else
            {
                TxtResult.Text = SendHelper.DescribeFailure(sr);
                LogStore.Add("Packet", "发送失败 msg_type=" + type + " → " + choice.Cv.DisplayName() + " " + SendHelper.LogLine(sr));
            }
        }
        catch (Exception ex)
        {
            TxtResult.Text = "发送异常：" + ex.Message;
        }
    }
}
