using System;
using Dalamud.Bindings.ImGui;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.UI;

/// The pairing an Owner command would go to, and the first reason it can't go there yet (null when it can).
public readonly record struct SendTarget(PairingState? Pairing, string? BlockedReason)
{
    public bool CanSend => BlockedReason is null;
}

/// The one readiness check every Owner send control uses, in the order the reasons are shown.
public static class SendReadiness
{
    public const string NoSubReason = "尚未与服从者配对。请在顶部选择主人身份的配对，或前往设置配对。";
    public const string ReconnectingReason = "正在重新连接 Oathbound 中继服务器，恢复后即可发送。";

    /// A short drop shouldn't make every send button flicker.
    private static readonly TimeSpan RelayGrace = TimeSpan.FromSeconds(2);

    private static int cachedFrame = -1;
    private static SendTarget cached;
    private static DateTime? relayDownSinceUtc;
    private static int relayFrame = -1;
    private static bool relayDown;

    /// The active pairing. Cached per frame, since many buttons ask.
    public static SendTarget For(Plugin plugin)
    {
        var frame = ImGui.GetFrameCount();
        if (frame == cachedFrame)
            return cached;
        cachedFrame = frame;
        cached = Check(plugin, plugin.Configuration.ActivePairing);
        return cached;
    }

    /// A specific pairing, e.g. the one a game or rulebook belongs to.
    public static SendTarget For(Plugin plugin, PairingState? pairing) => Check(plugin, pairing);

    private static SendTarget Check(Plugin plugin, PairingState? pairing)
    {
        if (pairing is not { Direction: PairingDirection.OwnerSide })
            return new SendTarget(null, NoSubReason);
        if (!pairing.IsPaired)
            return new SendTarget(pairing, $"你与 {pairing.PeerName ?? "你的服从者"} 的配对还未就绪，暂时无法发送。");
        if (RelayDown(plugin))
            return new SendTarget(pairing, ReconnectingReason);
        if (pairing.PeerRelayState == PeerRelayState.NeedsUpdate)
            return new SendTarget(pairing, $"{pairing.PeerName} 需要更新 Oathbound 才能收到你的命令。");
        return new SendTarget(pairing, null);
    }

    private static bool RelayDown(Plugin plugin)
    {
        var frame = ImGui.GetFrameCount();
        if (frame == relayFrame)
            return relayDown;
        relayFrame = frame;
        if (plugin.PeerMessenger.Connected)
            relayDownSinceUtc = null;
        else
            relayDownSinceUtc ??= DateTime.UtcNow;
        relayDown = relayDownSinceUtc is { } since && DateTime.UtcNow - since >= RelayGrace;
        return relayDown;
    }
}
