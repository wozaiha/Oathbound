using System;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Safety;

namespace Oathbound.Plugin.Commands;

/// The Owner's chat line for a command they sent: what went out, never whether it worked. Follows the same grammar
/// as ChatCommandListener.Resolve; anything only the Sub can resolve (an alias) is shown as sent.
public static class CommandDescriber
{
    /// `body` is the text after the trigger phrase.
    public static string Describe(string body)
    {
        var text = body.Trim();
        var (word, rest) = Split(text);
        var described = word.ToLowerInvariant() switch
        {
            "title" => Title(rest),
            "outfit" => Outfit(rest),
            "gesture" => Gesture(rest),
            "collar" => rest.ToLowerInvariant().Split(' ')[0] switch { "lock" => "锁上项圈", "unlock" => "解锁项圈", _ => null },
            "moodle" => Moodle(rest),
            "restraint" => Restraint(rest),
            "toy" => Toy(rest),
            "customtrigger" => CustomTrigger(rest),
            "teleport" => TeleportTarget.TryParse(rest, out var to) ? $"传送到你所在的 {to.World}" : null,
            "revert" when rest.Equals("all", StringComparison.OrdinalIgnoreCase) => "全部还原（项圈除外）",
            Rulebook.ConsequenceValidator.DeckWord => $"抽一张{(Split(Split(rest).Remainder).First.Equals("reward", StringComparison.OrdinalIgnoreCase) ? "奖励" : "惩罚")}牌",
            Rulebook.ConsequenceValidator.LedgerWord => $"账本 {rest}",
            ControlWords.Leash => Leash(text),
            _ => Control(text),
        };
        return described ?? $"\"{text}\"";
    }

    private static string? Title(string rest)
    {
        rest = LockTimerOption.StripSeconds(rest, out var seconds);
        var (verb, payload) = Split(rest);
        return verb.ToLowerInvariant() switch
        {
            "clear" => "清除称号",
            "create" when payload.Length > 0 => $"设置称号「{Name(payload)}」{Locked(seconds)}",
            "style" when TitleCommand.TryParseStyleCommand(payload, out var title, out _, out _, out _) => $"设置称号「{title}」{Locked(seconds)}",
            _ => null,
        };
    }

    private static string? Outfit(string rest)
    {
        rest = MoodleOption.Strip(LockTimerOption.StripSeconds(rest, out var seconds), out _);
        var (verb, payload) = Split(rest);
        return verb.ToLowerInvariant() switch
        {
            "unlock" => "解锁套装",
            "strip" when GearSlots.TryParseWireWord(payload.Trim(), out var stripped) => $"脱下{GearSlots.SlotName(stripped)}装备",
            "dress" when payload.Trim().Equals("all", StringComparison.OrdinalIgnoreCase) => "穿回全部装备",
            "dress" when GearSlots.TryParseWireWord(payload.Trim(), out var dressed) => $"穿回{GearSlots.SlotName(dressed)}装备",
            "wear" when payload.Length > 0 => $"穿上套装 {Name(payload)}{Locked(seconds)}",
            "lock" when payload.Length > 0 => $"锁定套装 {Name(payload)}{Locked(seconds)}",
            _ => null,
        };
    }

    private static string? Gesture(string rest)
    {
        var name = LockTimerOption.StripSeconds(rest, out var seconds).Trim();
        if (name.Length == 0)
            return null;
        if (name.Equals(CommandComposer.StopGestureWord, StringComparison.OrdinalIgnoreCase))
            return "停止动画";
        return $"播放 {Name(name)}" + (seconds is { } s ? $" 持续 {RestraintLock.Format(TimeSpan.FromSeconds(s))}" : "");
    }

    private static string? Moodle(string rest)
    {
        rest = LockTimerOption.StripSeconds(rest, out var seconds);
        var (verb, payload) = Split(rest);
        if (verb.Equals(CustomMoodle.CustomWord, StringComparison.OrdinalIgnoreCase))
            return CustomMoodle.TryDecode(payload, out var custom) ? $"应用状态「{MoodlesTextFormat.StripMarkup(custom.Title)}」{Locked(seconds)}" : null;
        if (verb.Equals(CustomMoodle.RemoveWord, StringComparison.OrdinalIgnoreCase) && CustomMoodle.TryDecodeId(payload, out _))
            return "移除自定义状态";
        return verb.ToLowerInvariant() switch
        {
            "clear" => "清除状态效果",
            "apply" when payload.Length > 0 => $"应用状态 {Name(payload)}{Locked(seconds)}",
            "remove" when payload.Length > 0 => $"移除状态 {Name(payload)}",
            _ => null,
        };
    }

    private static string? Restraint(string rest)
    {
        rest = MoodleOption.Strip(LockTimerOption.Strip(rest, out var restraintLock), out _);
        var locked = Locked(restraintLock.Seconds) + (restraintLock.Key is not null ? " 带钥匙" : "");
        var (verb, payload) = Split(rest);
        switch (verb.ToLowerInvariant())
        {
            case "unlock":
                return payload.Length == 0 ? "解锁全部束缚" : $"解锁 {Name(payload)}";
            case "timer" when RestraintCommand.TryParseTimerAdjust(payload, out var delta):
            {
                var amount = RestraintLock.Format(TimeSpan.FromSeconds(Math.Abs(delta)));
                return delta > 0 ? $"将束缚时间延长 {amount}" : $"将束缚时间缩短 {amount}";
            }
            case "lock" when RestraintCommand.TryParseLockCommand(payload, out var device, out _) && device.Length > 0:
                return $"锁上束缚 {device}{locked}";
            case "catalog" when RestraintCommand.TryParseCatalogCommand(payload, out _, out var label, out _, out _):
                return $"锁上束缚 {label}{locked}";
            case "wear" when RestraintCommand.TryParseWearCommand(payload, out _, out _, out var label, out _):
                return $"锁上束缚 {label}{locked}";
            default:
                return null;
        }
    }

    private static string? Toy(string rest)
    {
        const string patternPrefix = "pattern:";
        if (rest.Equals("stop", StringComparison.OrdinalIgnoreCase))
            return "停止玩具";
        if (rest.StartsWith(patternPrefix, StringComparison.OrdinalIgnoreCase))
            return $"玩具模式 {rest[patternPrefix.Length..].Trim()}";
        var (verb, payload) = Split(rest);
        return verb.ToLowerInvariant() switch
        {
            "vibrate" when ToyControlCommand.TryParseVibrateCommand(payload, out var intensity, out _) => $"以 {intensity}% 强度振动",
            "sequence" when ToyControlCommand.TryParseCustomSequenceCommand(payload, out var steps, out _) => $"播放含 {steps.Count} 步的玩具模式",
            _ => null,
        };
    }

    private static string? CustomTrigger(string rest)
    {
        rest = LockTimerOption.Strip(rest, out var restraintLock);
        if (rest.Trim().Equals("revert", StringComparison.OrdinalIgnoreCase))
            return "还原自定义触发器效果";
        var (verb, payload) = Split(rest);
        return verb.Equals("cast", StringComparison.OrdinalIgnoreCase) && CustomTriggerCommand.TryParseCastCommand(payload, out var label, out _)
            ? $"执行「{label}」{Locked(restraintLock.Seconds)}"
            : null;
    }

    /// `leash travel <payload>` or `leash [duty:pause] [length:N] [moodle:"..."]`.
    private static string? Leash(string text)
    {
        var (_, rest) = Split(text);
        var (word, payload) = Split(rest);
        if (word.Equals(CommandComposer.LeashTravelWord, StringComparison.OrdinalIgnoreCase))
            return TeleportTarget.TryParse(payload, out var to) ? $"牵引前往 {to.World}" : null;
        var bare = DutyPauseOption.Strip(LengthOption.Strip(MoodleOption.Strip(text, out _), out var yalms), out _);
        return bare.Trim().Equals(ControlWords.Leash, StringComparison.OrdinalIgnoreCase)
            ? $"牵引（{yalms ?? LengthOption.DefaultYalms} 码）"
            : null;
    }

    private static string? Control(string text) => text.ToLowerInvariant() switch
    {
        ControlWords.Unleash => "解除牵引",
        ControlWords.ClearTitle => "清除称号",
        ControlWords.ClearMoodle => "清除状态效果",
        ControlWords.Unlock => "解锁套装",
        _ => null,
    };

    private static string Locked(int? seconds) =>
        RestraintLock.FromSeconds(seconds).Duration is { } d ? $" （锁定 {RestraintLock.Format(d)}）" : "";

    private static string Name(string text) =>
        CommandSelector.TryRead(text, out var value, out _) ? value : text.Trim();

    private static (string First, string Remainder) Split(string text)
    {
        var trimmed = text.Trim();
        var space = trimmed.IndexOf(' ');
        return space < 0 ? (trimmed, "") : (trimmed[..space], trimmed[(space + 1)..].Trim());
    }
}
