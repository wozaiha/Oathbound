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
    private void DrawLedgerTab(RulebookDocument draft)
    {
        using var section = Section.Begin("rbLedger", "里程碑");
        IconGlyph.WrappedDisabled("执行规则时会累积积分。誓约和加分、扣分按钮均可改变积分，达到里程碑会触发相应操作。");
        DrawRuleListDetail("rbThresholdList", draft.Thresholds, t => t.Id, t => t.Name, "里程碑", RuleText.Threshold, x => DrawThresholdEditor(x),
            () =>
            {
                using var full = ImRaii.Disabled(draft.Thresholds.Count >= RulebookLimits.MaxThresholds);
                if (ImGui.Button("+ 新建里程碑"))
                    StartNew(draft.Thresholds, new LedgerThreshold { Name = "积分不足", Score = -5, Direction = ThresholdDirection.AtOrBelow, DrawCard = true, ResetTo = 0 }, t => t.Id);
            },
            "暂无里程碑。");
    }

    private const string NewSubNote = "需要服从者使用当前或更高版本的 Oathbound，旧版会拒绝整本规则手册。";

    private void DrawThresholdEditor(LedgerThreshold t, EditorPart part = EditorPart.All)
    {
        ImGui.PushID(t.Id);
        var changed = false;
        if (part != EditorPart.Outcomes)
        {
            if (DrawName(t.Name, out var name)) { t.Name = name; changed = true; }

            ImGui.TextUnformatted("当积分");
            var direction = (int)t.Direction;
            ItemWidth(130);
            if (ImGui.Combo("##direction", ref direction, ThresholdDirectionNames, ThresholdDirectionNames.Length)) { t.Direction = (ThresholdDirection)direction; changed = true; }
            ImGui.SameLine();
            var score = t.Score;
            ItemWidth(110);
            if (ImGui.InputInt("##score", ref score, 1, 5)) { t.Score = Math.Clamp(score, RulebookLimits.MinLedger, RulebookLimits.MaxLedger); changed = true; }

        }
        if (part != EditorPart.Details)
        {
            Section.SubHeading("执行");
            changed |= DrawConsequenceEditor("does", t.Consequence);
            var draw = t.DrawCard;
            if (ImGui.Checkbox($"同时抽取一张{CardPiles.DisplayName(t.Pile)}牌", ref draw)) { t.DrawCard = draw; changed = true; }
            IconGlyph.HelpMarker("达到或高于时抽取奖励，达到或低于时抽取惩罚。");
            var reset = t.ResetTo is not null;
            if (ImGui.Checkbox("随后重置积分", ref reset)) { t.ResetTo = reset ? 0 : null; changed = true; }
            if (t.ResetTo is { } to)
            {
                ImGui.SameLine();
                ItemWidth(110);
                if (ImGui.InputInt("重置为##reset", ref to, 1, 5)) { t.ResetTo = Math.Clamp(to, RulebookLimits.MinLedger, RulebookLimits.MaxLedger); changed = true; }
            }
            IconGlyph.HelpMarker("若不重置，触发一次后必须先离开该分数范围再返回才能再次触发。");
            ImGui.Spacing();
            var cd = t.CooldownSeconds;
            if (DrawCooldown("thresholdCooldown", ref cd, "此时间内不会再次触发。")) { t.CooldownSeconds = cd; changed = true; }
        }
        if (changed) plugin.Configuration.Save();
        if (part == EditorPart.All)
            DrawDoneButton();
        ImGui.PopID();
    }

    private static bool DrawLedgerDelta(string id, int value, Action<int> set)
    {
        ItemWidth(110);
        if (!ImGui.InputInt($"积分##{id}", ref value, 1, 5))
            return false;
        set(Math.Clamp(value, -RulebookLimits.MaxLedgerChange, RulebookLimits.MaxLedgerChange));
        return true;
    }
}
