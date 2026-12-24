using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.Games;

/// Built-in cards plus the player's own. Starter ids are stable so turning one off survives updates.
public static class GameDecks
{
    /// Keeps a prompt to one readable line.
    public const int MaxTextLength = 200;

    private static GameCard Card(string id, GameCardKind kind, GameCardFor who, PromptRating rating, string text) =>
        new() { Id = "starter-" + id, Kind = kind, For = who, Rating = rating, Text = text };

    public static readonly IReadOnlyList<GameCard> Starter =
    [
        Card("t01", GameCardKind.Truth, GameCardFor.Anyone, PromptRating.Mild, "你最先注意到我哪一点？"),
        Card("t02", GameCardKind.Truth, GameCardFor.Anyone, PromptRating.Mild, "你最喜欢我哪套衣服？为什么？"),
        Card("t03", GameCardKind.Truth, GameCardFor.Sub, PromptRating.Mild, "哪条规则其实让你暗自高兴？"),
        Card("t04", GameCardKind.Truth, GameCardFor.Owner, PromptRating.Mild, "我做什么会让你为我骄傲？"),
        Card("t05", GameCardKind.Truth, GameCardFor.Anyone, PromptRating.Spicy, "你最喜欢身体的哪个部位被亲吻？"),
        Card("t06", GameCardKind.Truth, GameCardFor.Sub, PromptRating.Spicy, "在别人看得见的地方，你愿意让我要求你做的最难为情的事是什么？"),
        Card("t07", GameCardKind.Truth, GameCardFor.Owner, PromptRating.Spicy, "如果现在只有我们两个人，你最想先对我做什么？"),
        Card("t08", GameCardKind.Truth, GameCardFor.Anyone, PromptRating.Spicy, "描述一下你最难忘的一次热吻。"),
        Card("t12", GameCardKind.Truth, GameCardFor.Anyone, PromptRating.Spicy, "我穿哪套衣服时，你最忍不住想碰我？"),
        Card("t13", GameCardKind.Truth, GameCardFor.Anyone, PromptRating.Spicy, "别人对你做过最撩人的事是什么？"),
        Card("t09", GameCardKind.Truth, GameCardFor.Anyone, PromptRating.Explicit, "你最特别的癖好是什么？第一次意识到是在什么时候？"),
        Card("t10", GameCardKind.Truth, GameCardFor.Sub, PromptRating.Explicit, "具体说说今晚你想让我怎么支配你。"),
        Card("t11", GameCardKind.Truth, GameCardFor.Owner, PromptRating.Explicit, "详细描述一下你现在想怎么占有我。"),
        Card("t14", GameCardKind.Truth, GameCardFor.Anyone, PromptRating.Explicit, "你在床上做过最大胆的事是什么？"),
        Card("t15", GameCardKind.Truth, GameCardFor.Anyone, PromptRating.Explicit, "口交时，你更喜欢为对方服务还是享受对方的服务？为什么？"),
        Card("t16", GameCardKind.Truth, GameCardFor.Anyone, PromptRating.Explicit, "你曾幻想对我做什么，却从没说出口？"),
        Card("t17", GameCardKind.Truth, GameCardFor.Sub, PromptRating.Explicit, "你愿意让我挑战的最大限度是什么？能到什么程度？"),

        Card("d01", GameCardKind.Dare, GameCardFor.Anyone, PromptRating.Mild, "摆出你最迷人的姿势，保持整整一分钟。"),
        Card("d02", GameCardKind.Dare, GameCardFor.Anyone, PromptRating.Mild, "夸我三句，一句比一句让人害羞。"),
        Card("d03", GameCardKind.Dare, GameCardFor.Sub, PromptRating.Mild, "跪在我脚边，直到下次轮到你。"),
        Card("d04", GameCardKind.Dare, GameCardFor.Owner, PromptRating.Mild, "摸摸我的头，真心夸我乖。"),
        Card("d05", GameCardKind.Dare, GameCardFor.Sub, PromptRating.Spicy, "从我的靴子开始，慢慢一路吻到我的嘴唇。"),
        Card("d06", GameCardKind.Dare, GameCardFor.Owner, PromptRating.Spicy, "把我按在最近的墙上，吻到我喘不过气。"),
        Card("d07", GameCardKind.Dare, GameCardFor.Anyone, PromptRating.Spicy, "慢慢为我跳一支膝上舞，直到我说停。"),
        Card("d08", GameCardKind.Dare, GameCardFor.Sub, PromptRating.Spicy, "爬到我身边，求我允许你继续玩。"),
        Card("d12", GameCardKind.Dare, GameCardFor.Anyone, PromptRating.Spicy, "和我热吻整整一分钟，双手可以放在腰部以上的任何地方。"),
        Card("d13", GameCardKind.Dare, GameCardFor.Anyone, PromptRating.Spicy, "亲吻并轻咬我的脖子，直到我发出声音。"),
        Card("d14", GameCardKind.Dare, GameCardFor.Anyone, PromptRating.Spicy, "用牙齿脱下我的一件衣服。"),
        Card("d09", GameCardKind.Dare, GameCardFor.Anyone, PromptRating.Explicit, "跪下来为我口交，直到我让你停下。"),
        Card("d10", GameCardKind.Dare, GameCardFor.Sub, PromptRating.Explicit, "按我说的姿势弯下腰，在我抚摸你时保持不动。"),
        Card("d11", GameCardKind.Dare, GameCardFor.Owner, PromptRating.Explicit, "就在这里，按你喜欢的方式占有我，久一点。"),
        Card("d15", GameCardKind.Dare, GameCardFor.Anyone, PromptRating.Explicit, "慢慢为我口交，全程看着我的眼睛。"),
        Card("d16", GameCardKind.Dare, GameCardFor.Anyone, PromptRating.Explicit, "在我面前自慰，直到我说停。"),
        Card("d17", GameCardKind.Dare, GameCardFor.Sub, PromptRating.Explicit, "慢慢骑在我身上，高潮前先征得我的允许。"),
        Card("d18", GameCardKind.Dare, GameCardFor.Owner, PromptRating.Explicit, "用手取悦我，直到我求你停下，然后继续。"),

        Card("f01", GameCardKind.Forfeit, GameCardFor.Anyone, PromptRating.Mild, "用我指定的昵称称呼我，直到游戏结束。"),
        Card("f02", GameCardKind.Forfeit, GameCardFor.Anyone, PromptRating.Mild, "深深鞠躬并在 /say 频道认输。"),
        Card("f03", GameCardKind.Forfeit, GameCardFor.Sub, PromptRating.Mild, "跪下感谢我的教导。"),
        Card("f04", GameCardKind.Forfeit, GameCardFor.Owner, PromptRating.Mild, "让我选择你下一个情感动作，毫无怨言地照做。"),
        Card("f05", GameCardKind.Forfeit, GameCardFor.Sub, PromptRating.Spicy, "坐在我腿上，让我随意抚摸你一分钟。"),
        Card("f06", GameCardKind.Forfeit, GameCardFor.Owner, PromptRating.Spicy, "让我主导，按我的心意吻你。"),
        Card("f07", GameCardKind.Forfeit, GameCardFor.Anyone, PromptRating.Spicy, "在我脖子上只有我们知道的地方留下印记。"),
        Card("f08", GameCardKind.Forfeit, GameCardFor.Sub, PromptRating.Spicy, "礼貌地问我，你该受到什么惩罚。"),
        Card("f12", GameCardKind.Forfeit, GameCardFor.Anyone, PromptRating.Spicy, "脱到只剩内衣，直到赢下一轮。"),
        Card("f09", GameCardKind.Forfeit, GameCardFor.Sub, PromptRating.Explicit, "跪下来用嘴取悦我，直到我满意。"),
        Card("f10", GameCardKind.Forfeit, GameCardFor.Owner, PromptRating.Explicit, "今晚在床上由我做主，一切听我的。"),
        Card("f11", GameCardKind.Forfeit, GameCardFor.Anyone, PromptRating.Explicit, "说出你对我最大胆的念头，然后付诸行动。"),
        Card("f13", GameCardKind.Forfeit, GameCardFor.Anyone, PromptRating.Explicit, "为我口交，直到我说停。"),
        Card("f14", GameCardKind.Forfeit, GameCardFor.Sub, PromptRating.Explicit, "让自己停在高潮边缘，得到我的允许后才能高潮。"),
        Card("f15", GameCardKind.Forfeit, GameCardFor.Owner, PromptRating.Explicit, "躺好，让我随意支配你。"),
    ];

    public static IEnumerable<GameCard> Enabled(GamesConfig config) =>
        Starter.Where(c => !config.DisabledStarterCards.Contains(c.Id)).Concat(config.Cards.Where(c => Clean(c.Text).Length > 0));

    /// A random enabled card of that kind, for that role, at or below the rating; null when there's none.
    public static GameCard? Draw(GamesConfig config, GameCardKind kind, bool forOwner, PromptRating maxRating)
    {
        var who = forOwner ? GameCardFor.Owner : GameCardFor.Sub;
        var pool = Enabled(config).Where(c => c.Kind == kind && c.Rating <= maxRating && (c.For == GameCardFor.Anyone || c.For == who)).ToList();
        return pool.Count == 0 ? null : pool[Random.Shared.Next(pool.Count)];
    }

    /// One line, no quotes (they delimit the text in a game notice), at most MaxTextLength.
    public static string Clean(string text)
    {
        var flat = string.Join(' ', text.Replace('"', '\'').Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return flat.Length <= MaxTextLength ? flat : flat[..MaxTextLength].TrimEnd();
    }

    [Conditional("DEBUG")]
    public static void Validate()
    {
        foreach (var card in Starter)
            if (card.Text.Length > MaxTextLength || card.Text.Contains('"'))
                Plugin.Log.Error($"Game deck: starter card {card.Id} is too long or has a quote.");
        foreach (var dup in Starter.GroupBy(c => c.Id).Where(g => g.Count() > 1))
            Plugin.Log.Error($"Game deck: starter id {dup.Key} is used twice.");
    }
}
