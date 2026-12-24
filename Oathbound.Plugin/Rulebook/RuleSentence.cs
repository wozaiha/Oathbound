using System;
using System.Collections.Generic;
using System.Linq;

namespace Oathbound.Plugin.Rulebook;

/// Each rule as one plain sentence: what sets it off, then what happens. Built from the same fragments as RuleText,
/// with points and card draws phrased the way players think of them.
public static class RuleSentence
{
    public static string Of(object rule, string owner) => rule switch
    {
        Oath o => For(o),
        PlaceRule p => For(p),
        PresenceRule p => For(p, owner),
        TimeRule t => For(t),
        LedgerThreshold t => For(t),
        DeckCard c => For(c),
        ShopItem i => For(i),
        _ => "",
    };

    /// Every rule of a document by id.
    public static Dictionary<string, string> ById(RulebookDocument doc, string owner)
    {
        var map = new Dictionary<string, string>();
        foreach (var o in doc.Oaths) map[o.Id] = For(o);
        foreach (var c in doc.Deck) map[c.Id] = For(c);
        foreach (var p in doc.Places) map[p.Id] = For(p);
        foreach (var p in doc.Presence) map[p.Id] = For(p, owner);
        foreach (var t in doc.Thresholds) map[t.Id] = For(t);
        foreach (var t in doc.Times) map[t.Id] = For(t);
        foreach (var i in doc.Shop) map[i.Id] = For(i);
        if (doc.Ladder is { Stages.Count: > 0 } ladder)
            map[Ladder.RuleId] = $"共 {ladder.Stages.Count} 级束缚，每次收紧或放宽一级。";
        return map;
    }

    public static string For(Oath oath)
    {
        var parts = new List<string> { RuleText.Cap(OathText.Describe(oath)) + "." };
        if (OathConditions.IsRitual(oath.Condition))
        {
            Add(parts, "已完成", Points(oath.LedgerPerDone));
            Add(parts, "已错过", Points(oath.LedgerPerMissed));
        }
        Add(parts, "履约时", Outcome(oath.Kept, oath.KeptLedger));
        Add(parts, "违约时", Outcome(oath.Broken, oath.BrokenLedger));
        return string.Join(" ", parts);
    }

    public static string For(PlaceRule rule)
    {
        var places = rule.Places.Count == 0 ? "（未设置地点）" : string.Join(", ", rule.Places.Select(RulebookPlaces.Describe));
        var parts = new List<string>();
        Add(parts, $"进入 {places} 时", Outcome(rule.Enter));
        Add(parts, "离开时", Outcome(rule.Leave));
        return parts.Count == 0 ? $"正在监测 {places}，尚未设置操作。" : string.Join(" ", parts);
    }

    public static string For(PresenceRule rule, string owner)
    {
        var arrive = Outcome(rule.Arrive);
        if (rule.LeashOnArrive) arrive = Join(arrive, $"由 {owner} 牵引你");
        if (!string.IsNullOrWhiteSpace(rule.ArriveTell)) arrive = Join(arrive, $"你向 {owner} 发送「{rule.ArriveTell.Trim()}」");
        var depart = Outcome(rule.Depart);
        if (rule.UnleashOnDepart) depart = Join(depart, "解除牵引");
        if (!string.IsNullOrWhiteSpace(rule.DepartTell)) depart = Join(depart, $"你向 {owner} 发送「{rule.DepartTell.Trim()}」");
        var parts = new List<string>();
        Add(parts, $"{owner} 进入 {rule.RangeYalms:0} 码范围内时", arrive);
        Add(parts, "对方离开时", depart);
        return parts.Count == 0 ? $"正在监测 {owner} 是否在附近，尚未设置操作。" : string.Join(" ", parts);
    }

    public static string For(TimeRule rule)
    {
        var when = rule.Trigger == TimeTrigger.OnLogin ? "每次你登录时" : $"{RuleText.Days(rule.Weekdays)} {OathText.Clock(rule.Minutes)}";
        return $"{when}: {Outcome(rule.Consequence) ?? "暂无"}.";
    }

    public static string For(LedgerThreshold t)
    {
        var does = Outcome(t.Consequence);
        if (t.DrawCard) does = Join(does, $"抽取{CardPiles.DisplayName(t.Pile)}");
        if (t.ResetTo is { } to) does = Join(does, $"将积分重置为 {to}");
        return $"积分达到 {t.Score} 或{(t.Direction == ThresholdDirection.AtOrAbove ? "更高" : "更低")}时：{does ?? "暂无"}。";
    }

    public static string For(DeckCard card) =>
        $"{(card.Pile == CardPile.Reward ? "奖励" : "惩罚")}牌：{Outcome(card.Consequence) ?? "暂无"}。";

    public static string For(ShopItem item)
    {
        var what = !string.IsNullOrWhiteSpace(item.Name) ? item.Name.Trim()
            : item.DrawReward ? "抽取奖励" : Outcome(item.Consequence) ?? "暂无";
        return $"花费 {item.Price} 积分：{what}。";
    }

    /// "+5 points" / "draw a punishment" / the command's own description, joined; null when there's nothing.
    public static string? Outcome(IReadOnlyList<string> commands, int ledger = 0)
    {
        var parts = new List<string>();
        if (ledger != 0)
            parts.Add(Points(ledger)!);
        foreach (var command in commands)
            parts.Add(Describe(command));
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    public static string Describe(string command)
    {
        var trimmed = command.Trim();
        var space = trimmed.IndexOf(' ');
        var word = space < 0 ? trimmed : trimmed[..space];
        var rest = space < 0 ? "" : trimmed[(space + 1)..];
        if (word.Equals(ConsequenceValidator.LedgerWord, StringComparison.OrdinalIgnoreCase) && LedgerCommand.TryParse(rest, out var delta, out _))
            return Points(delta)!;
        if (word.Equals(ConsequenceValidator.DeckWord, StringComparison.OrdinalIgnoreCase) && CardPiles.TryParseDraw(rest, out var pile))
            return $"抽取{CardPiles.DisplayName(pile)}";
        return ConsequenceText.Describe(trimmed);
    }

    /// Points a command list adds (positive) or takes (negative), or 0.
    public static int PointsIn(IReadOnlyList<string> commands)
    {
        var total = 0;
        foreach (var command in commands)
        {
            var trimmed = command.Trim();
            var space = trimmed.IndexOf(' ');
            if (space > 0 && trimmed[..space].Equals(ConsequenceValidator.LedgerWord, StringComparison.OrdinalIgnoreCase)
                && LedgerCommand.TryParse(trimmed[(space + 1)..], out var delta, out _))
                total += delta;
        }
        return total;
    }

    private static string? Points(int n) => n == 0 ? null : $"{(n > 0 ? "+" : "")}{n} 积分";

    private static string? Join(string? a, string b) => a is null ? b : $"{a}, {b}";

    private static void Add(List<string> parts, string label, string? outcome)
    {
        if (outcome is not null)
            parts.Add($"{label}: {outcome}.");
    }
}
