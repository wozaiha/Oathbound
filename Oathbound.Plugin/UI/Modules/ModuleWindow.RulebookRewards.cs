using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Relay;
using Oathbound.Plugin.Rulebook;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

public sealed partial class ModuleWindow
{
    private void DrawDeckTab(RulebookDocument draft)
    {
        var config = plugin.Configuration;
        using (Section.Begin("rbDeckDraws", "自动抽牌"))
        {
            IconGlyph.WrappedDisabled("以下设置适用于整副牌组。负面事件抽取惩罚，正面事件抽取奖励。");
            var d = draft.DrawOn;
            var changed = false;
            if (ImGui.BeginTable("rbDrawOn", 2, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("触发惩罚的条件：");
                var b = d.OathBroken; if (ImGui.Checkbox("违背誓约", ref b)) { d.OathBroken = b; changed = true; }
                var w = d.Wipe; if (ImGui.Checkbox("队伍团灭", ref w)) { d.Wipe = w; changed = true; }
                var de = d.Death; if (ImGui.Checkbox("对方角色死亡", ref de)) { d.Death = de; changed = true; }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("触发奖励的条件：");
                var k = d.OathKept; if (ImGui.Checkbox("履行誓约", ref k)) { d.OathKept = k; changed = true; }
                ImGui.EndTable();
            }
            var cd = d.CooldownSeconds;
            if (DrawCooldown("drawOnCooldown", ref cd, "指定秒数内最多自动抽一次。")) { d.CooldownSeconds = cd; changed = true; }
            if (changed) config.Save();
        }

        using var section = Section.Begin("rbDeck", $"卡牌（{draft.Deck.Count}/{RulebookLimits.MaxDeckCards}）");
        IconGlyph.WrappedDisabled("每次从对应牌堆随机抽取一张，也可在概览页手动抽取。");
        float Chance(DeckCard card)
        {
            var total = draft.Deck.Where(c => c.Pile == card.Pile).Sum(c => c.Weight);
            return total > 0 ? card.Weight * 100f / total : 0;
        }
        DrawRuleListDetail("rbCardList", draft.Deck, c => c.Id, c => c.Name, "卡牌",
            c => [("执行", RuleText.Cap(ConsequenceText.Describe(c.Consequence))), ("概率", $"{Chance(c):0}%{(c.Once ? "，仅一次" : "")}")],
            c => DrawCardEditor(draft, c),
            () =>
            {
                using var full = ImRaii.Disabled(draft.Deck.Count >= RulebookLimits.MaxDeckCards);
                if (ImGui.Button("+ 惩罚"))
                    StartNew(draft.Deck, new DeckCard { Name = "惩罚", Pile = CardPile.Punishment }, c => c.Id);
                ImGui.SameLine();
                if (ImGui.Button("+ 奖励"))
                    StartNew(draft.Deck, new DeckCard { Name = "奖励", Pile = CardPile.Reward }, c => c.Id);
            },
            "暂无卡牌，空牌堆不会产生结果。",
            group: c => c.Pile == CardPile.Punishment ? "惩罚" : "奖励",
            badge: c => $"{Chance(c):0}%",
            display: draft.Deck.OrderBy(c => c.Pile == CardPile.Punishment ? 0 : 1));
    }

    private void DrawShopTab(RulebookDocument draft)
    {
        using var section = Section.Begin("rbShop", $"商店（{draft.Shop.Count}/{RulebookLimits.MaxShopItems}）");
        IconGlyph.WrappedDisabled("服从者可自行决定何时用积分购物。主人和规则均无法代为购买。");
        if (draft.Shop.Count > 0)
            Status.Line(StatusKind.Caution, NewSubNote);
        DrawRuleListDetail("rbShopList", draft.Shop, i => i.Id, i => i.Name, "商品", RuleText.Shop, x => DrawShopEditor(x),
            () =>
            {
                using var full = ImRaii.Disabled(draft.Shop.Count >= RulebookLimits.MaxShopItems);
                if (ImGui.Button("+ 新建商品"))
                    StartNew(draft.Shop, new ShopItem { Name = "小奖励", Price = 10, DrawReward = true }, i => i.Id);
            },
            "暂无商品。", badge: i => $"{i.Price} 分");
    }

    private static readonly string[] TimeTriggerNames = ["指定时刻", "对方登录时"];

    private void DrawShopEditor(ShopItem item, EditorPart part = EditorPart.All)
    {
        ImGui.PushID(item.Id);
        var changed = false;
        if (part != EditorPart.Outcomes)
        {
            if (DrawName(item.Name, out var name)) { item.Name = name; changed = true; }
            var price = item.Price;
            ItemWidth(110);
            if (ImGui.InputInt("价格（积分）##price", ref price, 1, 10)) { item.Price = Math.Clamp(price, RulebookLimits.MinPrice, RulebookLimits.MaxPrice); changed = true; }
        }
        if (part != EditorPart.Details)
        {
            var draw = item.DrawReward;
            if (ImGui.RadioButton("抽一张奖励牌##shopDraw", draw) && !draw)
            {
                item.DrawReward = true;
                item.Consequence.Clear();
                changed = true;
            }
            ImGui.SameLine();
            if (ImGui.RadioButton("执行操作##shopRun", !draw) && draw)
            {
                item.DrawReward = false;
                changed = true;
            }
            if (!item.DrawReward)
                changed |= DrawConsequenceEditor("gives", item.Consequence);
            else
                IconGlyph.WrappedDisabled("奖励牌堆为空时无法购买，也不会扣分。");
            var hasCooldown = item.CooldownSeconds > 0;
            if (ShowAdvanced(hasCooldown) && ImGui.Checkbox("冷却时间##shopHasCooldown", ref hasCooldown))
            {
                item.CooldownSeconds = hasCooldown ? 24 * 3600 : 0;
                changed = true;
            }
            if (hasCooldown)
            {
                ImGui.SameLine();
                var hours = Math.Max(1, item.CooldownSeconds / 3600);
                ItemWidth(100);
                if (ImGui.InputInt("购买间隔（小时）##shopHours", ref hours, 1, 24)) { item.CooldownSeconds = Math.Clamp(hours, 1, 24 * 30) * 3600; changed = true; }
            }
        }
        if (changed) plugin.Configuration.Save();
        if (part == EditorPart.All)
            DrawDoneButton();
        ImGui.PopID();
    }

    private void DrawCardEditor(RulebookDocument draft, DeckCard card, EditorPart part = EditorPart.All)
    {
        ImGui.PushID(card.Id);
        var changed = false;
        if (part != EditorPart.Outcomes)
        {
            if (DrawName(card.Name, out var name)) { card.Name = name; changed = true; }

            var pile = (int)card.Pile;
            ItemWidth(160);
            if (ImGui.Combo("牌堆##card", ref pile, CardPileNames, CardPileNames.Length)) { card.Pile = (CardPile)pile; changed = true; }
            IconGlyph.HelpMarker("负面事件触发惩罚，正面事件触发奖励。");

            if (ShowAdvanced(card.Weight != 1 || card.Once))
            {
            var weight = card.Weight;
            ItemWidth(120);
            if (ImGui.InputInt("权重##card", ref weight, 1, 5)) { card.Weight = Math.Clamp(weight, RulebookLimits.MinCardWeight, RulebookLimits.MaxCardWeight); changed = true; }
            var total = draft.Deck.Where(c => c.Pile == card.Pile).Sum(c => c.Weight);
            ImGui.SameLine();
            ImGui.TextDisabled($"占{CardPiles.DisplayName(card.Pile)}抽牌次数的 {(total > 0 ? card.Weight * 100f / total : 0):0}%");
            IconGlyph.HelpMarker("权重越大越容易抽中。权重 3 的卡牌被抽中的概率是权重 1 的三倍。");

            var once = card.Once;
            if (ImGui.Checkbox("仅一次##card", ref once)) { card.Once = once; changed = true; }
            IconGlyph.HelpMarker("抽中后从牌堆移除，直到你重新发送规则手册。");
            }

        }
        if (part != EditorPart.Details)
        {
            Section.SubHeading("执行");
            changed |= DrawConsequenceEditor("does", card.Consequence);
        }
        if (changed) plugin.Configuration.Save();
        if (part == EditorPart.All)
            DrawDoneButton();
        ImGui.PopID();
    }
}
