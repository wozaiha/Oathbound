using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Rulebook;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

public sealed partial class ModuleWindow
{
    private static readonly string[] LadderFailedStruggleNames = ["关闭", "每次挣扎失败", "每 2 次", "每 3 次", "每 4 次", "每 5 次", "每 6 次", "每 7 次", "每 8 次", "每 9 次"];

    /// A saved restraint as a stage puts it on: the ladder is its lock, so any timer or key comes off.
    private static string StageCommand(string command)
    {
        var (word, rest) = SplitCommand(command);
        return rest.Length == 0 ? command : $"{word} {LockTimerOption.Strip(rest, out _).Trim()}";
    }

    private void DrawLadderSection(RulebookDocument draft)
    {
        var config = plugin.Configuration;
        var ladder = draft.Ladder;
        var count = ladder?.Stages.Count ?? 0;
        using var section = Section.Begin("rbLadder", $"阶梯（{count}/{RulebookLimits.MaxLadderStages} 级）");
        IconGlyph.WrappedDisabled("束缚可逐级收紧或放宽。每级对应一种束缚，锁定至阶梯变化。设置至少一级后，任何规则结果都能收紧或放宽阶梯。");
        if (count > 0)
            Status.Line(StatusKind.Caution, NewSubNote);

        var changed = false;
        var restraintChoices = SavedConsequenceChoices().Where(c => c.Kind == "束缚")
            .Select(c => (c.Display, Command: StageCommand(OwnerMoodleOverride.ForSend(config, c.Cmd))))
            .Where(c => ConsequenceValidator.CheckStageCommand(c.Command) is null)
            .ToList();

        for (var i = 0; ladder is not null && i < ladder.Stages.Count; i++)
        {
            var stage = ladder.Stages[i];
            ImGui.PushID(stage.Id);
            Section.SubHeading($"第 {i + 1} 级");
            if (DrawName(stage.Name, out var name)) { stage.Name = name; changed = true; }

            ItemWidth(260);
            var preview = stage.Command.Length == 0 ? "选择束缚" : RuleText.Cap(ConsequenceText.Describe(stage.Command));
            if (ImGui.BeginCombo("##stageRestraint", preview))
            {
                if (restraintChoices.Count == 0)
                    ImGui.TextDisabled("请先在束缚模块保存束缚。");
                foreach (var (display, command) in restraintChoices)
                    if (ImGui.Selectable($"{display}##{command}", command == stage.Command))
                    {
                        stage.Command = command;
                        changed = true;
                    }
                ImGui.EndCombo();
            }
            ContinueRowOrWrap(Scaled(150));
            ItemWidth(150);
            var struggle = (int)stage.Struggle;
            if (ImGui.Combo("##stageStruggle", ref struggle, RestraintStruggle.LevelNames, RestraintStruggle.LevelNames.Length))
            {
                stage.Struggle = (StruggleLevel)struggle;
                changed = true;
            }
            IconGlyph.HelpMarker("孤注一掷：挣脱则放宽一级，失败则收紧一级。");

            if (stage.Command.Length > 0 && ConsequenceValidator.CheckStageCommand(stage.Command) is { } problem)
                Status.Line(StatusKind.Caution, RuleText.Cap(problem));
            else if (stage.Struggle != StruggleLevel.None && stage.Command.Length > 0 && !RestraintStruggle.Accepts(stage.Command))
                Status.Line(StatusKind.Caution, "该束缚不支持挣扎设置，无法挣脱。");

            using (ImRaii.Disabled(i == 0))
            {
                if (ImGui.Button("上移"))
                {
                    (ladder.Stages[i - 1], ladder.Stages[i]) = (ladder.Stages[i], ladder.Stages[i - 1]);
                    changed = true;
                }
            }
            ImGui.SameLine();
            using (ImRaii.Disabled(i == ladder.Stages.Count - 1))
            {
                if (ImGui.Button("下移"))
                {
                    (ladder.Stages[i + 1], ladder.Stages[i]) = (ladder.Stages[i], ladder.Stages[i + 1]);
                    changed = true;
                }
            }
            ImGui.SameLine();
            if (ImGui.Button("移除"))
            {
                ladder.Stages.RemoveAt(i);
                changed = true;
                ImGui.PopID();
                break;
            }
            ImGui.PopID();
        }

        using (ImRaii.Disabled(count >= RulebookLimits.MaxLadderStages))
        {
            if (ImGui.Button("+ 添加一级"))
            {
                draft.Ladder ??= new Ladder();
                draft.Ladder.Stages.Add(new LadderStage { Name = $"第 {draft.Ladder.Stages.Count + 1} 级", Struggle = StruggleLevel.Medium });
                changed = true;
            }
        }

        if (draft.Ladder is { Stages.Count: > 0 } l)
        {
            Section.SubHeading("调整条件");
            IconGlyph.WrappedDisabled("任意结果中的收紧或放宽、概览页中的收紧与放宽按钮，以及：");
            ItemWidth(200);
            var failed = Math.Clamp(l.FailedStruggles, 0, RulebookLimits.MaxLadderFailedStruggles);
            if (ImGui.Combo("挣扎失败时收紧##ladderFailed", ref failed, LadderFailedStruggleNames, LadderFailedStruggleNames.Length))
            {
                l.FailedStruggles = failed;
                changed = true;
            }
            IconGlyph.HelpMarker("仅统计对方尝试挣脱你设置的其他锁时的失败次数，不含阶梯自身的束缚。");

            var decays = l.DecayHours > 0;
            if (ImGui.Checkbox("自动放宽##ladderDecay", ref decays))
            {
                l.DecayHours = decays ? 8 : 0;
                changed = true;
            }
            if (decays)
            {
                ImGui.SameLine();
                ItemWidth(100);
                var hours = l.DecayHours;
                if (ImGui.InputInt("小时内未收紧##ladderDecayHours", ref hours, 1, 8))
                {
                    l.DecayHours = Math.Clamp(hours, 1, RulebookLimits.MaxLadderDecayHours);
                    changed = true;
                }
            }
        }
        else if (draft.Ladder is { Stages.Count: 0 })
            draft.Ladder = null;

        if (changed)
            config.Save();
    }

    private void DrawSubLadder(PairingState pairing, RulebookDocument accepted)
    {
        if (accepted.Ladder is not { Stages.Count: > 0 } ladder)
            return;
        var service = plugin.RulebookService;
        var state = pairing.Rulebook.Ladder;
        using var section = Section.Begin("rbSubLadder", "你的阶梯");
        for (var i = 0; i < ladder.Stages.Count; i++)
        {
            var stage = ladder.Stages[i];
            var here = state.Stage == i + 1;
            var text = $"{(here ? "> " : "  ")}第 {i + 1} 级：{RulebookService.LadderStageName(ladder, i + 1)} · {ConsequenceText.Describe(stage.Command)}" +
                (stage.Struggle == StruggleLevel.None ? "" : $"，挣扎难度 {RestraintStruggle.LevelNames[(int)stage.Struggle].ToLowerInvariant()}");
            IconGlyph.WrappedColored(here ? Theme.Caution : Theme.Muted, text);
        }
        if (state.Stage == 0)
            Status.Line(StatusKind.Ok, "你未受阶梯束缚。");
        else if (!service.IsRunning(pairing))
            IconGlyph.WrappedDisabled("已暂停，当前束缚已解除。规则手册恢复运行时将重新施加。");
        else if (state.Released)
            IconGlyph.WrappedDisabled("此级束缚已解除，直到下次调整阶梯。");
        if (ladder.FailedStruggles > 1)
            IconGlyph.WrappedDisabled($"挣扎已失败 {state.FailedStruggles} / {ladder.FailedStruggles} 次，达到上限时收紧。");
        if (service.LadderDecayLeft(pairing) is { } decay)
            IconGlyph.WrappedDisabled($"若未收紧，将在 {TimeText.Until(decay)} 自动放宽。");
        if (state.StruggleNextTryUtc is { } next && next > DateTime.UtcNow)
            IconGlyph.WrappedDisabled($"下次可挣扎时间：{TimeText.Until(next)}。");
    }
}
