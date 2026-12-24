using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.UI;

/// What the relay last said about the other person's live connection, with the update reminder when their version is
/// too old for live messaging.
public static class PeerRelayStatus
{
    public static string Describe(PairingState pairing) => pairing.PeerRelayState switch
    {
        PeerRelayState.Reachable => "在线",
        PeerRelayState.Offline => "离线",
        PeerRelayState.NeedsUpdate => "需要更新 Oathbound",
        _ => "尚未收到回应",
    };

    public static void Draw(Plugin plugin, PairingState pairing)
    {
        var state = pairing.PeerRelayState;
        var color = state switch
        {
            PeerRelayState.Reachable => Theme.Ok,
            PeerRelayState.NeedsUpdate => Theme.Caution,
            _ => Theme.TextMuted,
        };
        ImGui.TextColored(color, Describe(pairing));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(state == PeerRelayState.NeedsUpdate
                ? $"{pairing.PeerName} 使用的旧版 Oathbound 仍通过悄悄话接收命令，更新前无法收到你的命令。"
                : "根据双方最近的命令或通知判断。");
        if (state == PeerRelayState.NeedsUpdate)
            DrawAskToUpdate(plugin, pairing);
    }

    /// Sends one plain tell only when pressed, at most once a minute per pairing.
    public static void DrawAskToUpdate(Plugin plugin, PairingState pairing)
    {
        var wait = plugin.ChatSender.ReminderWaitSeconds(pairing);
        using (ImRaii.Disabled(wait > 0))
        {
            if (ImGui.SmallButton($"提醒对方更新##askUpdate_{pairing.Id}"))
                plugin.ChatSender.SendUpdateReminder(pairing);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(wait > 0
                ? $"已发送，{wait} 秒后可再次发送。"
                : $"向 {pairing.PeerName} 发送一条悄悄话：\n「{Commands.ChatSender.UpdateReminderText}」");
    }
}
