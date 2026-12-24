using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.UI;

/// How the Owner's views word where a module's latest command stands with the Sub's apply receipt.
public static class CommandMarkText
{
    /// Null for a Sub whose version doesn't confirm, where the "last sent by you" caption already says it all.
    public static StatusMessage? Describe(CommandMark? mark, string who, string what) => mark?.State switch
    {
        CommandConfirmation.Confirmed => new StatusMessage(StatusKind.Ok, $"已确认，{who} 的客户端已执行你上一条「{what}」命令。"),
        CommandConfirmation.Waiting => new StatusMessage(StatusKind.Info, $"正在等待 {who} 的客户端确认上一条「{what}」命令…"),
        CommandConfirmation.NotConfirmed => new StatusMessage(StatusKind.Caution, $"已发送，尚未确认。{who} 的客户端未及时回应上一条「{what}」命令。"),
        CommandConfirmation.Refused => new StatusMessage(StatusKind.Error, $"上一条「{what}」命令被拒绝，原因是{mark.Code.ToOwnerText()}。此处显示执行前的状态。"),
        _ => null,
    };

    /// The estimate's caveat, wherever the Owner sees it.
    public static string EstimateCaveat(PairingState pairing) => pairing.PeerSendsReceipts
        ? "根据你发送且未被对方客户端拒绝的命令推算。除解除牵引会收到通知外，无法获知服从者是否执行了紧急停止或自行解除限制。如有误，请清除估计状态。"
        : "根据已发送的命令推算。对方版本不支持命令确认。除解除牵引会收到通知外，你无法获知对方是否紧急停止、自行解除限制或拒绝了命令。如有误，请清除估计状态。";
}
