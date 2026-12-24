using System;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Relay;

namespace Oathbound.Plugin.Commands;

/// The Owner's one local line per command: what was sent, and whether it reached the Sub. It says a command took
/// effect only when the Sub's apply receipt says so; for a Sub whose version doesn't confirm, it says "Sent".
public sealed class OwnerSendFeedback : IDisposable
{
    private readonly PluginConfig config;
    private readonly PeerMessenger messenger;
    private readonly OwnerReceiptTracker receipts;

    public OwnerSendFeedback(PluginConfig config, PeerMessenger messenger, OwnerReceiptTracker receipts)
    {
        this.config = config;
        this.messenger = messenger;
        this.receipts = receipts;
        messenger.SendResult += OnResult;
        receipts.CommandOutcome += OnOutcome;
    }

    public void Dispose()
    {
        messenger.SendResult -= OnResult;
        receipts.CommandOutcome -= OnOutcome;
    }

    /// Why a frame didn't reach the other person, in words for the user.
    public static string Explain(PeerDelivery delivery) => delivery switch
    {
        PeerDelivery.Offline or PeerDelivery.Held => "对方离线",
        PeerDelivery.NeedsUpdate => "对方需要先更新 Oathbound",
        PeerDelivery.OverLimit => "命令过多，请等待几秒",
        PeerDelivery.OverBudget => "Oathbound 中继服务器已达每日限额，请稍后再试",
        PeerDelivery.RelayUnreachable => "暂时无法连接 Oathbound 中继服务器",
        PeerDelivery.NotReady => "此配对尚未就绪",
        _ => "无法发送",
    };

    private void OnResult(PeerSendResult result)
    {
        if (config.FindPairingById(result.PairingId) is not { } pairing)
            return;
        var who = pairing.PeerName ?? "你的伙伴";

        if (result.Kind == PeerMessagePlaintext.NoticeKind)
        {
            // Only the grant answers a button press; the rest are automatic and stay quiet.
            if (result.Text == CommandComposer.GrantLeaveKeyword && result.Delivery is not (PeerDelivery.Delivered or PeerDelivery.Held))
                OathboundChat.Print($"未能准许下线，{who} 未收到许可：{Explain(result.Delivery)}。");
            return;
        }
        if (pairing.Direction != PairingDirection.OwnerSide)
            return;

        var what = CommandDescriber.Describe(result.Text);
        switch (result.Delivery)
        {
            case PeerDelivery.Delivered:
                // OnOutcome reports it: applied, refused, not confirmed, or "Sent" for a Sub that doesn't confirm.
                break;
            case PeerDelivery.Held:
                OathboundChat.Print($"已发送给 {who}：{what}，等待对方重新连接。");
                break;
            default:
                OathboundChat.Print($"未送达 {who}：{what}，原因是{Explain(result.Delivery)}。");
                break;
        }
    }

    private void OnOutcome(CommandOutcome outcome)
    {
        if (config.FindPairingById(outcome.PairingId) is not { Direction: PairingDirection.OwnerSide } pairing)
            return;
        var who = pairing.PeerName ?? "你的服从者";
        var what = CommandDescriber.Describe(outcome.Text);
        switch (outcome.Kind)
        {
            case CommandOutcomeKind.Legacy:
                OathboundChat.Print($"已发送给 {who}：{what}。");
                break;
            case CommandOutcomeKind.NotConfirmed:
                OathboundChat.Print($"已发送给 {who}：{what}，对方客户端尚未回应。");
                break;
            case CommandOutcomeKind.Applied when outcome.Previous != CommandOutcomeKind.Legacy:
                OathboundChat.Print(outcome.Late ? $"{who}：{what}，最终已生效。" : $"{who}：{what}，已生效。");
                break;
            case CommandOutcomeKind.Refused:
                OathboundChat.Print($"{who}：{what}，已拒绝，{outcome.Code.ToOwnerText()}。");
                break;
        }
    }
}
