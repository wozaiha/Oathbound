using System;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.UI;

/// User-facing vocabulary only. Wire serializers and stable identities never consume these strings.
public static class CommandPresentation
{
    public static string Action(CustomTriggerAction action) => action.Kind switch
    {
        CustomTriggerActionKind.Title => $"称号 ·「{action.TitleText}」",
        CustomTriggerActionKind.Outfit => $"套装 · {action.OutfitDesignName}",
        CustomTriggerActionKind.Gesture => $"动作 · {action.GestureAnimationName}",
        CustomTriggerActionKind.Moodle => action.CustomMoodle is { } custom
            ? $"状态 · {MoodlesTextFormat.StripMarkup(custom.Title)}（主人编写）"
            : $"状态 · {MoodlesTextFormat.StripMarkup(action.MoodleStatusName)}",
        CustomTriggerActionKind.Restraint => $"束缚 · {action.RestraintDeviceName}",
        CustomTriggerActionKind.Chat => $"聊天 ·「{action.ChatText}」",
        _ => "未知操作",
    };

    public static string RuleName(RestraintRuleKind kind) => kind switch
    {
        RestraintRuleKind.ForcedPose => "强制姿势",
        RestraintRuleKind.WalkOnly => "仅限步行",
        RestraintRuleKind.ActionBlock => "禁用技能",
        RestraintRuleKind.Blindfolded => "已蒙眼",
        RestraintRuleKind.Gagged => "已戴口塞",
        RestraintRuleKind.ArmsCuffed => "手铐",
        RestraintRuleKind.LegsCuffed => "脚镣",
        RestraintRuleKind.FullBodyCuffed => "全身束缚",
        _ => "未知规则",
    };

    public static string Rule(RestraintRuleAssignment rule)
    {
        var name = RuleName(rule.Kind);
        return rule.Kind switch
        {
            RestraintRuleKind.ForcedPose => rule.PoseModeId == 0 ? $"{name} · 动画模组" : $"{name} · {Pose(rule.PoseModeId)}",
            RestraintRuleKind.Blindfolded => rule.BlindfoldLevel == BlindfoldLevel.Full ? name : $"{name} · {rule.BlindfoldLevel}",
            RestraintRuleKind.Gagged => (rule.GagLevel == GagLevel.Heavy ? name : $"{name} · {rule.GagLevel}") + (rule.CustomizePresetId is null ? "" : " · Customize+"),
            _ => name,
        };
    }

    /// Mods often name the group after the animation and give it plain "Enable"/"Disabled" options.
    private static readonly string[] GenericOptionNames = ["enable", "enabled", "disable", "disabled", "on", "off", "yes", "no", "none", "default"];

    /// The group when the option name is generic, otherwise "Group - Option".
    public static string AnimationDisplayName(string groupName, string animationName)
    {
        var group = groupName.Trim();
        var option = animationName.Trim();
        if (group.Length == 0)
            return option;
        if (option.Length == 0 || Array.Exists(GenericOptionNames, n => string.Equals(n, option, StringComparison.OrdinalIgnoreCase)))
            return group;
        if (string.Equals(group, option, StringComparison.OrdinalIgnoreCase))
            return option;
        return $"{group} · {option}";
    }

    public static string Pose(int id) => id switch { 1 => "席地坐下", 2 => "坐下", 3 => "小憩", _ => "未知姿势" };
}
