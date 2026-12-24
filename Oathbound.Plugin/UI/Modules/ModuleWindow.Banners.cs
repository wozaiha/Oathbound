using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Safety;

namespace Oathbound.Plugin.UI;

/// The Active banner at the top of each module with state: the Sub's real state, or what the Owner last sent.
public sealed partial class ModuleWindow
{
    private static readonly HashSet<string> BannerModules = ["title", "outfit", "animation", "moodles", "restraints", "toycontrol", "collar", "follow"];

    private void DrawActiveBanner(bool isOwner)
    {
        if (!BannerModules.Contains(activeModule))
            return;
        if (isOwner)
            DrawOwnerBanner();
        else
            ActiveBanner.Draw("activeBanner", "当前生效", DrawSubBannerBody);
    }

    /// False when there's nothing to show, so the banner says so.
    private static bool BannerLine(string? text, params string?[] pills)
    {
        if (text is null)
            return false;
        ImGui.TextUnformatted(text);
        foreach (var pill in pills)
            if (pill is not null)
                ActiveBanner.Pill(pill);
        return true;
    }

    internal static string MoodleRemoveCommand(EstimatedMoodle moodle) =>
        moodle.CustomId is { } id ? new CustomMoodle { Id = id }.RemoveCommand() : $"moodle {CustomMoodle.RemoveWord} {CommandSelector.Quote(moodle.Name)}";

    private void EndNowButton(string id, string command, string help)
    {
        ImGui.SameLine();
        SendButton.Draw(plugin, new SendSpec($"bannerEnd_{id}", "立即结束") { Command = command, Help = help, Small = true });
    }

    private string PeerName(Guid? pairingId, string fallback) =>
        pairingId is { } id && plugin.Configuration.FindPairingById(id)?.PeerName is { } name ? name : fallback;

    private bool DrawSubBannerBody()
    {
        var state = plugin.RuntimeState;
        switch (activeModule)
        {
            case "title":
                return BannerLine(state.TitleText ?? (state.TitleApplied ? "称号" : null), state.TitleForceLocked ? "由主人锁定" : null,
                    TimeText.Left(plugin.Configuration.OwnerLocks.Title?.ExpiresAtUtc));
            case "outfit":
                var outfitLine = BannerLine(state.OutfitName ?? (state.OutfitForceLocked ? "套装" : null), state.OutfitForceLocked ? "由主人锁定" : null,
                    TimeText.Left(plugin.Configuration.OwnerLocks.Outfit?.ExpiresAtUtc));
                var stripped = plugin.OutfitCommand.StrippedSlots;
                var strippedLine = BannerLine(stripped.Count > 0 ? $"主人已移除：{string.Join(", ", stripped.Select(GearSlots.SlotName))}" : null);
                return outfitLine | strippedLine;
            case "animation":
                var hold = plugin.GestureCommand.HoldSecondsLeft;
                return BannerLine(plugin.GestureCommand.HeldName, hold is { } left ? TimeText.Left(TimeSpan.FromSeconds(left)) : null);
            case "moodles":
                return DrawSubMoodleLines();
            case "restraints":
                return DrawWornRestraintLines();
            case "toycontrol":
                return BannerLine(plugin.ToyControlCommand.CurrentStatus is { } toy ? $"{toy.IntensityPercent}% - {toy.Description}" : null,
                    state.ToyControlForceLocked ? "由主人锁定" : null);
            case "collar":
                return BannerLine(state.CollarForceLocked ? $"{PeerName(plugin.Configuration.CollarOwningPairingId, "你的主人")} 已锁定 {plugin.CollarCommand.CurrentPreset?.Name ?? "项圈"}" : null);
            case "follow":
                var follow = plugin.FollowCommand;
                return BannerLine(follow.IsLeashed ? $"由 {PeerName(follow.LeashedPairingId, "你的主人")} 牵引，长度 {follow.EffectiveLength:0} 码" : null,
                    follow.IsPaused ? "已暂停" : null, follow.IsSlack ? "已放松" : null);
            default:
                return false;
        }
    }

    private bool DrawSubMoodleLines()
    {
        var catalog = plugin.Configuration.MoodlesMapping.LocalCatalog.Values;
        var any = false;
        foreach (var locked in plugin.Configuration.OwnerLocks.Moodles.ToList())
            any |= BannerLine(MoodlesTextFormat.StripMarkup(locked.Name), "由主人锁定", TimeText.Left(locked.ExpiresAtUtc));
        foreach (var (source, statusId) in plugin.Configuration.AttachedMoodleHolds.ToList())
        {
            if (source.StartsWith(AttachedMoodleLedger.LockPrefix))
                continue;
            var name = catalog.FirstOrDefault(e => e.StatusId == statusId.ToString())?.Name ?? "状态效果";
            var from = source == AttachedMoodleLedger.OutfitSource ? "套装"
                : source == AttachedMoodleLedger.FollowSource ? "牵引"
                : source == AttachedMoodleLedger.CollarSource ? "项圈"
                : source.StartsWith(AttachedMoodleLedger.RestraintPrefix) ? "束缚"
                : "来自主人";
            any |= BannerLine(MoodlesTextFormat.StripMarkup(name), from);
        }
        return any;
    }

    /// Each worn restraint with its lock, and Take off / Struggle / key Unlock where allowed.
    private bool DrawWornRestraintLines()
    {
        var restraints = plugin.RestraintCommand;
        var worn = restraints.Worn.ToList();
        if (worn.Count == 0)
        {
            restraintActionResult = null;
            return false;
        }

        foreach (var w in worn)
        {
            ImGui.PushID($"worn_{w.RuntimeId}");
            var l = w.Lock;
            BannerLine(w.Reference,
                l is null ? "未锁定" : l.ExpiresAtUtc is { } end ? $"已锁定，{TimeText.Left(end)}" : "已锁定",
                l is not null ? $"由 {PeerName(l.ByPairingId, "你的主人")} 设置" : null,
                l?.Struggle.Allowed == true ? "可挣扎" : null,
                l?.Key is not null ? "有钥匙" : null);
            if (l is null)
            {
                using var caged = ImRaii.Disabled(plugin.CageService.IsCaged);
                if (ImGui.Button("取下"))
                    restraintActionResult = restraints.TakeOff(w.RuntimeId)
                        ? StatusMessage.Ok($"已取下 {w.Reference}。")
                        : StatusMessage.Error(restraints.LastFailureReason ?? $"无法取下 {w.Reference}。");
            }
            else
            {
                if (RestraintCommand.StruggleAvailable(w) is { } setting)
                    DrawStruggleButton(w, setting);
                if (l.Key is not null)
                    DrawRestraintKeyRow(w);
            }
            ImGui.PopID();
        }
        Status.Line(restraintActionResult);
        return true;
    }

    private void DrawOwnerBanner()
    {
        if (plugin.Configuration.GetActivePairing() is not { Direction: PairingDirection.OwnerSide, IsPaired: true } pairing)
            return;
        if (activeModule == "collar")
        {
            ActiveBanner.Draw("activeBanner", $"{pairing.PeerName} 的项圈", () =>
            {
                if (plugin.OwnerCollarStatus.For(pairing) is not { } status)
                    return false;
                var name = status.State != Relay.CollarStatusReporter.Unlocked ? plugin.OwnerStatusEstimates.ForBanner(pairing)?.LastCollarName(pairing) : null;
                var state = status.State switch
                {
                    Relay.CollarStatusReporter.Locked => "已锁定",
                    Relay.CollarStatusReporter.Unlocked => "已解锁",
                    Relay.CollarStatusReporter.Broken => "已脱落",
                    _ => "未知",
                };
                return BannerLine($"{name ?? "项圈"} {state}", OwnerCollarStatusStore.IsStale(status) ? "近期未上报" : null);
            }, "由服从者的客户端上报。");
            return;
        }

        var estimate = plugin.OwnerStatusEstimates.ForBanner(pairing);
        var mark = CommandMarkText.Describe(estimate?.MarkFor(activeModule), pairing.PeerName ?? "你的服从者", ModuleCommandWord(activeModule));
        ActiveBanner.Draw("activeBanner", $"已发送给 {pairing.PeerName}", () =>
            {
                var any = estimate is not null && DrawOwnerBannerBody(estimate);
                if (mark is null)
                    return any;
                if (!any)
                    ImGui.TextDisabled("当前无生效项目。");
                Status.Line(mark);
                return true;
            },
            pairing.PeerSendsReceipts
                ? "你最近发送且对方客户端未拒绝的命令。"
                : "你最近发送的命令。无法查看服从者的实际状态。",
            estimate is null ? null : () => plugin.OwnerStatusEstimates.ClearModule(pairing.Id, activeModule));
    }

    private static string ModuleCommandWord(string module) => module switch
    {
        "animation" => "动画",
        "moodles" => "状态",
        "restraints" => "束缚",
        "toycontrol" => "玩具",
        "follow" => "牵引",
        "title" => "称号",
        "outfit" => "套装",
        "collar" => "项圈",
        _ => module,
    };

    private bool DrawOwnerBannerBody(OwnerStatusEstimate estimate)
    {
        switch (activeModule)
        {
            case "title":
                if (!BannerLine(estimate.LastTitle, TimeText.Left(estimate.TitleEndsAtUtc) ?? "已锁定"))
                    return false;
                EndNowButton("title", "title clear", "立即清除称号。");
                return true;
            case "outfit":
                if (!BannerLine(estimate.LastOutfit, TimeText.Left(estimate.OutfitEndsAtUtc) ?? (estimate.LastOutfitLocked ? "已锁定" : null)))
                    return false;
                if (estimate.LastOutfitLocked)
                    EndNowButton("outfit", "outfit unlock", "立即解锁套装，服从者仍会穿着它。");
                return true;
            case "animation":
                return BannerLine(estimate.LastAnimation);
            case "moodles":
                var any = false;
                foreach (var moodle in estimate.Moodles.ToList())
                {
                    any |= BannerLine(moodle.Name, TimeText.Left(moodle.EndsAtUtc));
                    EndNowButton($"moodle_{moodle.Name}", MoodleRemoveCommand(moodle), "立即移除此状态。");
                }
                return any;
            case "restraints":
                foreach (var restraint in estimate.Restraints.ToList())
                {
                    BannerLine(restraint.Reference,
                        restraint.ExpiresAtUtc is { } until ? TimeText.Left(until) : "已锁定",
                        restraint.HasKey ? "有钥匙" : null);
                    SendButton.Draw(plugin, new SendSpec($"bannerUnlock_{restraint.Reference}", "解锁")
                    {
                        Command = $"restraint unlock {restraint.Reference}",
                        Help = "立即解锁并移除此束缚。",
                        Small = true,
                    });
                }
                return estimate.Restraints.Count > 0;
            case "toycontrol":
                return BannerLine(estimate.LastToy);
            case "follow":
                return BannerLine(estimate.Leashed ? $"已牵引，长度 {estimate.LeashLength:0} 码" : null, estimate.Leashed && estimate.PauseInDuties ? "副本内暂停" : null);
            default:
                return false;
        }
    }
}
