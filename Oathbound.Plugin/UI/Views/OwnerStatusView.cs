using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.UI;

/// The active Sub's estimated state with its caveat and a Clear button.
public static class OwnerStatusView
{
    /// `includeRestraints` false leaves the per-restraint Unlock rows to the caller (Sub Control lists them itself).
    public static void Draw(Plugin plugin, bool includeRestraints = true)
    {
        if (plugin.Configuration.GetActivePairing() is not { Direction: PairingDirection.OwnerSide } pairing)
            return;

        var estimate = plugin.OwnerStatusEstimates.For(pairing);
        if (estimate is null)
        {
            IconGlyph.WrappedDisabled("估计状态：暂无生效项目。");
        }
        else
        {
            var parts = new List<string>();
            if (estimate.Gagged) parts.Add("已戴口塞");
            if (estimate.Blindfolded) parts.Add("已蒙眼");
            if (estimate.Restrained) parts.Add("受束缚");
            if (estimate.Leashed) parts.Add("被牵引");
            Layout.TextWithActions($"估计状态：{string.Join(", ", parts)}", Layout.ActionsWidth("清除估计状态"), t => Status.Inline(StatusKind.Info, t));
            if (ImGui.Button("清除估计状态##ownerStatusClear"))
                plugin.OwnerStatusEstimates.Clear(pairing.Id);
            if (includeRestraints)
                DrawRestraints(plugin, estimate);
        }
        if (plugin.OwnerStatusEstimates.ForBanner(pairing) is { } sent)
            DrawTimedLocks(plugin, sent);
        IconGlyph.HelpMarker(CommandMarkText.EstimateCaveat(pairing));
    }

    /// Titles, outfits and moodles sent with a timer, each with an End now.
    private static void DrawTimedLocks(Plugin plugin, Commands.OwnerStatusEstimate estimate)
    {
        void Row(string what, DateTime end, string command, string id)
        {
            Layout.TextWithActions($"{what}（{TimeText.Until(end)} 解除）", Layout.ActionsWidth("立即结束"));
            SendButton.Draw(plugin, new SendSpec($"ownerEnd_{id}", "立即结束") { Command = command, Small = true });
        }
        if (estimate.LastTitle is { } title && estimate.TitleEndsAtUtc is { } titleEnd)
            Row($"称号「{title}」", titleEnd, "title clear", "title");
        if (estimate.LastOutfit is { } outfit && estimate.OutfitEndsAtUtc is { } outfitEnd)
            Row($"套装「{outfit}」", outfitEnd, "outfit unlock", "outfit");
        foreach (var moodle in estimate.Moodles.Where(m => m.EndsAtUtc is not null).ToList())
            Row($"状态「{moodle.Name}」", moodle.EndsAtUtc!.Value, ModuleWindow.MoodleRemoveCommand(moodle), $"moodle_{moodle.Name}");
    }

    /// One row per restraint sent, with its lock and an Unlock that sends `restraint unlock <name>`.
    private static void DrawRestraints(Plugin plugin, Commands.OwnerStatusEstimate estimate)
    {
        foreach (var restraint in estimate.Restraints.ToList())
        {
            var lockText = restraint.ExpiresAtUtc is { } until
                ? $"{TimeText.Until(until)} 解锁"
                : "已锁定";
            if (restraint.HasKey)
                lockText += "，有钥匙";
            Layout.TextWithActions($"{restraint.Reference} ({lockText})", Layout.ActionsWidth("解锁"));
            SendButton.Draw(plugin, new SendSpec($"ownerUnlock_{restraint.Reference}", "解锁") { Command = $"restraint unlock {restraint.Reference}", Small = true });
        }
    }
}
