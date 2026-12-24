using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Ipc;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Glamourer.Api.Enums;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

public sealed partial class ModuleWindow
{
    private int toyVibrateIntensity = 50;
    private bool toyVibrateHasDuration;
    private bool toyVibrateIsPermanent;
    private int toyVibrateDurationSeconds = 10;
    private string toyIntifaceAddress = "";

    /// Non-null while editing an existing pattern in place.
    private string toyPatternNameInput = "";
    private bool toyPatternLoopInput;

    private readonly List<PatternStep> toyPatternStepsInput = new();
    private string? toyPatternEditingId;
    private string? toyPatternError;

    private ToyTriggerKind toyTriggerKindInput = ToyTriggerKind.HealthPercent;
    private int toyTriggerHealthThresholdInput = 50;
    private RestraintRuleKind toyTriggerRestrictionKindInput = RestraintRuleKind.Gagged;

    private readonly HashSet<uint> toyTriggerSpellJobIdsInput = new();

    private readonly HashSet<uint> toyTriggerSpellActionIdsInput = new();
    private string toyTriggerSpellJobSearch = "";
    private string toyTriggerSpellActionSearch = "";
    private bool toyTriggerUsePatternInput;
    private int toyTriggerIntensityInput = 50;
    private bool toyTriggerHasDurationInput;
    private int toyTriggerDurationSecondsInput = 10;
    private string toyTriggerPatternNameInput = "";
    private int toyTriggerCooldownInput = 5;
    private string? editingToyTriggerId;

    private readonly HashSet<uint> toyTriggerEmoteIdsInput = new();
    private string toyTriggerEmoteSearch = "";

    private readonly List<string> toyTriggerSourcePlayersInput = new();
    private string toyTriggerSourcePlayerInput = "";

    private void DrawToyControlModule()
    {
        var config = plugin.Configuration;
        if (!config.ToyControlAcknowledged)
        {
            Status.Line(StatusKind.Caution, "请先在「设置 > 服务条款」中确认玩具控制风险，再到「设置 > 权限」启用。");
            DrawOpenPermissionButton(false, "toyPerm");
        }

        if (toyIntifaceAddress.Length == 0)
            toyIntifaceAddress = config.IntifaceAddress;

        var connectionBox = Section.Begin("toyConnection", "连接");
        var intiface = plugin.IntifaceIpc;
        ItemWidth(260);
        using (ImRaii.Disabled(intiface.IsConnected || intiface.IsConnecting))
            ImGui.InputText("Intiface 地址##toyControl", ref toyIntifaceAddress, 128);
        IconGlyph.HelpMarker("Intiface Central 的地址。仅在 Intiface 中更改过地址时才需修改。");

        if (intiface.IsConnected)
        {
            ContinueRowOrWrap(ButtonWidth("断开连接"));
            if (ImGui.Button("断开连接##toyControl"))
                intiface.Disconnect();
        }
        else
        {
            var connectLabel = intiface.IsConnecting ? "连接中…" : "连接";
            ContinueRowOrWrap(ButtonWidth(connectLabel));
            using (ImRaii.Disabled(intiface.IsConnecting || toyIntifaceAddress.Trim().Length == 0))
            if (ImGui.Button($"{connectLabel}##toyControl"))
            {
                config.IntifaceAddress = toyIntifaceAddress.Trim();
                config.Save();
                intiface.Connect(config.IntifaceAddress);
            }
        }

        var status = intiface.IsConnected ? $"已连接 {intiface.ConnectedDeviceCount} 台设备" : intiface.IsConnecting ? "连接中…" : "未连接";
        IconGlyph.WrappedDisabled(status);
        if (intiface.LastError is { Length: > 0 } error)
            Status.Line(StatusKind.Error, error);

        ImGui.Spacing();
        using (ImRaii.Disabled(!intiface.IsConnected || plugin.CageService.IsCaged))
        if (ImGui.Button("立即停止##toyControlLocal"))
            plugin.ToyControlCommand.ForceStop();
        IconGlyph.HelpMarker(plugin.CageService.IsCaged ? "笼中无法自行停止，但紧急停止仍可停止所有设备。" : "立即停止所有设备。");
        connectionBox.Dispose();

        using (Section.Begin("toyStatus", "状态"))
            ToyStatusView.DrawSub(plugin.ToyControlCommand, intiface.IsConnected);

        var limitsBox = Section.Begin("toyLimits", "限制");
        var defaultMaxDuration = config.DefaultMaxDurationSeconds;
        ItemWidth(160);
        if (ImGui.SliderInt("默认最长时长（秒）##toyControlDefaultMax", ref defaultMaxDuration, 1, ToyControlCommand.MaxDurationSeconds))
        {
            config.DefaultMaxDurationSeconds = defaultMaxDuration;
            config.Save();
        }
        IconGlyph.HelpMarker($"未指定时长时的运行时间，最多 {ToyControlCommand.MaxDurationSeconds} 秒。");

        var permanentBackstop = config.PermanentBackstopSeconds;
        ItemWidth(160);
        if (ImGui.InputInt("永久模式安全时限（秒）##toyControlPermanentBackstop", ref permanentBackstop))
        {
            config.PermanentBackstopSeconds = Math.Max(1, permanentBackstop);
            config.Save();
        }
        IconGlyph.HelpMarker("永久模式命令的最长运行时间，默认 4 小时。");
        limitsBox.Dispose();

        using (Section.Begin("toyPatterns"))
            DrawToyPatternEditor();

        using (Section.Begin("toyTriggers"))
            DrawToyTriggerEditor();
    }

    private readonly ListDetail toyPatternList = new();
    private const string NewPatternKey = "new:pattern";

    /// The Owner's saved patterns are sent by value, since the Sub may not have them; `ownerCanSend` enables that.
    private void DrawToyPatternEditor(bool? ownerCanSend = null)
    {
        var config = plugin.Configuration;
        Section.SubHeading("自定义模式");
        var items = config.ToyPatterns.Select(p => new ListDetailItem($"pattern:{p.Id}", p.Name,
            $"{p.Steps.Count} 步{(p.Loop ? "，循环" : "")}")).ToList();
        if (toyPatternList.Selected == NewPatternKey)
            items.Add(new ListDetailItem(NewPatternKey, "新建模式"));

        toyPatternList.Draw("toyPatterns", items,
            () =>
            {
                if (!ImGui.Button("+ 新建##toyPattern"))
                    return;
                ResetToyPatternInput();
                toyPatternList.Select(NewPatternKey);
            },
            item =>
            {
                if (item is null)
                {
                    IconGlyph.WrappedDisabled("选择模式或点击「+ 新建」。");
                    return;
                }
                var pattern = config.ToyPatterns.FirstOrDefault(p => $"pattern:{p.Id}" == item.Key);
                if (pattern is not null)
                {
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(Theme.AccentHover, pattern.Name);
                    ImGui.SameLine();
                    var usedBy = config.ToyTriggerRules.Count(r => string.Equals(r.PatternName, pattern.Name, StringComparison.OrdinalIgnoreCase));
                    if (ConfirmDelete.Button($"deleteToyPattern{pattern.Id}", pattern.Name,
                            detail: usedBy == 0 ? null : $"使用此模式的 {usedBy} 个自动触发器将被关闭。"))
                    {
                        config.ToyPatterns.Remove(pattern);
                        // Disable, rather than orphan, triggers that named this pattern.
                        foreach (var rule in config.ToyTriggerRules.Where(r => string.Equals(r.PatternName, pattern.Name, StringComparison.OrdinalIgnoreCase)))
                            rule.Enabled = false;
                        config.Save();
                        ResetToyPatternInput();
                        toyPatternList.Deleted();
                        return;
                    }
                    if (ownerCanSend is { } canSend)
                    {
                        ImGui.SameLine();
                        SendButton.Draw(plugin, new SendSpec($"toyPatternSend{pattern.Id}", "发送") { Command = ToyControlCommand.BuildCustomSequenceCommand(pattern.Steps, pattern.Loop) });
                        IconGlyph.HelpMarker("将此模式发送给服从者，对方无需预先保存。");
                    }
                }
                DrawToyPatternForm();
            },
            () => toyPatternList.Selected == NewPatternKey
                ? toyPatternNameInput.Trim().Length > 0 || toyPatternStepsInput.Count > 0
                : config.ToyPatterns.FirstOrDefault(p => p.Id == toyPatternEditingId) is { } edited
                  && (edited.Name != toyPatternNameInput.Trim() || edited.Loop != toyPatternLoopInput
                      || !edited.Steps.Select(x => (x.IntensityPercent, x.DurationMs)).SequenceEqual(toyPatternStepsInput.Select(x => (x.IntensityPercent, x.DurationMs)))),
            item =>
            {
                ResetToyPatternInput();
                if (config.ToyPatterns.FirstOrDefault(p => $"pattern:{p.Id}" == item?.Key) is { } pattern)
                    LoadToyPatternDraft(pattern);
            },
            "暂无自定义模式，点击「+ 新建」添加。");
    }

    private void LoadToyPatternDraft(ToyPattern pattern)
    {
        toyPatternEditingId = pattern.Id;
        toyPatternNameInput = pattern.Name;
        toyPatternLoopInput = pattern.Loop;
        toyPatternStepsInput.Clear();
        toyPatternStepsInput.AddRange(pattern.Steps.Select(s => new PatternStep { IntensityPercent = s.IntensityPercent, DurationMs = s.DurationMs }));
    }

    private void DrawToyPatternForm()
    {
        var config = plugin.Configuration;
        ImGui.Spacing();
        IconGlyph.WrappedDisabled(toyPatternEditingId is null ? "新建模式" : "编辑模式");
        ItemWidth(200);
        ImGui.InputText("名称##toyPatternName", ref toyPatternNameInput, 64);
        IconGlyph.HelpMarker("不能与内置模式或其他已保存模式重名。");
        ImGui.Checkbox("循环##toyPatternLoop", ref toyPatternLoopInput);
        IconGlyph.HelpMarker("循环执行各步骤，直到停止。");
        ImGui.Spacing();

        ImGui.Indent();
        for (var i = 0; i < toyPatternStepsInput.Count; i++)
        {
            var step = toyPatternStepsInput[i];
            IconGlyph.WrappedDisabled($"第 {i + 1} 步");
            ItemWidth(140);
            var intensity = step.IntensityPercent;
            if (ImGui.SliderInt($"强度##toyPatternStep{i}", ref intensity, 0, 100, "%d%%"))
                step.IntensityPercent = intensity;
            IconGlyph.HelpMarker("此步骤的振动强度。");

            ContinueRowOrWrap(160);
            ItemWidth(120);
            var durationMs = step.DurationMs;
            if (ImGui.InputInt($"毫秒##toyPatternStepDuration{i}", ref durationMs))
                step.DurationMs = Math.Max(0, durationMs);
            IconGlyph.HelpMarker("步骤时长（毫秒）。0 表示保持到停止。");

            ContinueRowOrWrap(ButtonWidth("上移"));
            using (ImRaii.Disabled(i == 0))
            if (ImGui.Button($"上移##toyPatternStep{i}"))
            {
                (toyPatternStepsInput[i - 1], toyPatternStepsInput[i]) = (toyPatternStepsInput[i], toyPatternStepsInput[i - 1]);
                break;
            }

            ContinueRowOrWrap(ButtonWidth("下移"));
            using (ImRaii.Disabled(i == toyPatternStepsInput.Count - 1))
            if (ImGui.Button($"下移##toyPatternStep{i}"))
            {
                (toyPatternStepsInput[i + 1], toyPatternStepsInput[i]) = (toyPatternStepsInput[i], toyPatternStepsInput[i + 1]);
                break;
            }

            ContinueRowOrWrap(ButtonWidth("移除"));
            if (ImGui.Button($"移除##toyPatternStep{i}"))
            {
                toyPatternStepsInput.RemoveAt(i);
                break;
            }

            if (i < toyPatternStepsInput.Count - 1)
                ImGui.Separator();
        }
        ImGui.Unindent();

        ImGui.Spacing();
        if (ImGui.Button("添加步骤##toyPattern"))
            toyPatternStepsInput.Add(new PatternStep { IntensityPercent = 50, DurationMs = 500 });

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        if (ImGui.Button("保存模式##toyPattern"))
        {
            var name = toyPatternNameInput.Trim();
            if (name.Length == 0)
                toyPatternError = "请输入模式名称。";
            else if (toyPatternStepsInput.Count == 0)
                toyPatternError = "模式至少需要一个步骤。";
            else if (ToyControlCommand.IsBuiltInPattern(name))
                toyPatternError = "此名称已由内置模式使用。";
            else if (config.ToyPatterns.Any(p => p.Id != toyPatternEditingId && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
                toyPatternError = "已有同名自定义模式。";
            else
            {
                toyPatternError = null;
                var existing = toyPatternEditingId is { } id ? config.ToyPatterns.FirstOrDefault(p => p.Id == id) : null;
                var target = existing ?? new ToyPattern();
                var oldName = existing?.Name;
                target.Name = name;
                target.Loop = toyPatternLoopInput;
                target.Steps = toyPatternStepsInput.Select(s => new PatternStep { IntensityPercent = s.IntensityPercent, DurationMs = s.DurationMs }).ToList();
                if (existing is null)
                    config.ToyPatterns.Add(target);
                else if (!string.Equals(oldName, name, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var rule in config.ToyTriggerRules.Where(r => string.Equals(r.PatternName, oldName, StringComparison.OrdinalIgnoreCase)))
                        rule.PatternName = name;
                }
                config.Save();
                LoadToyPatternDraft(target);
                toyPatternList.Select($"pattern:{target.Id}");
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("取消##toyPattern"))
        {
            if (config.ToyPatterns.FirstOrDefault(p => p.Id == toyPatternEditingId) is { } original)
                LoadToyPatternDraft(original);
            else
            {
                ResetToyPatternInput();
                toyPatternList.Select(null);
            }
        }
        if (toyPatternError is { Length: > 0 } error)
            Status.Line(StatusKind.Error, error);
    }

    private void ResetToyPatternInput()
    {
        toyPatternEditingId = null;
        toyPatternNameInput = "";
        toyPatternLoopInput = false;
        toyPatternStepsInput.Clear();
        toyPatternError = null;
    }

    /// Gated on ToyTriggersAcknowledged only; ToyControl and its acknowledgement cover Owner commands.
    private void DrawToyTriggerEditor()
    {
        Section.SubHeading("自动触发器");

        var config = plugin.Configuration;

        if (!config.ToyTriggersAcknowledged)
        {
            Status.Line(StatusKind.Caution, "请先在「设置 > 服务条款」确认自动触发风险。");
            DrawOpenSettingsButton("查看风险确认##toyTriggersAck", SettingsTab.Tos);
            return;
        }

        var runtimeState = plugin.RuntimeState;
        if (runtimeState.ToyTriggersSuspended)
        {
            Status.Line(StatusKind.Caution, "紧急停止已暂停触发器。手动恢复之前不会再次触发。");
            if (ImGui.Button("恢复触发器##toyTriggers"))
                runtimeState.ToyTriggersSuspended = false;
            IconGlyph.HelpMarker("在紧急停止后重新启用触发器。");
            ImGui.Spacing();
        }

        var items = config.ToyTriggerRules.Select(r => new ListDetailItem($"trigger:{r.Id}", DescribeTrigger(r), r.Enabled ? null : "已关闭",
            Tooltip: DescribeTrigger(r, full: true))).ToList();
        if (toyTriggerList.Selected == NewTriggerKey)
            items.Add(new ListDetailItem(NewTriggerKey, "新建触发器"));

        toyTriggerList.Draw("toyTriggers", items,
            () =>
            {
                if (!ImGui.Button("+ 新建##toyTrigger"))
                    return;
                ResetToyTriggerDraft();
                toyTriggerList.Select(NewTriggerKey);
            },
            item =>
            {
                if (item is null)
                {
                    IconGlyph.WrappedDisabled("选择触发器或点击「+ 新建」。");
                    return;
                }
                if (config.ToyTriggerRules.FirstOrDefault(r => $"trigger:{r.Id}" == item.Key) is { } rule)
                {
                    var enabled = rule.Enabled;
                    if (ImGui.Checkbox($"开启##toyTriggerEnabled{rule.Id}", ref enabled))
                    {
                        rule.Enabled = enabled;
                        config.Save();
                    }
                    ImGui.SameLine();
                    if (ConfirmDelete.Button($"deleteToyTrigger{rule.Id}", item.Label))
                    {
                        config.ToyTriggerRules.Remove(rule);
                        config.Save();
                        ResetToyTriggerDraft();
                        toyTriggerList.Deleted();
                        return;
                    }
                    if (rule.PatternName is { Length: > 0 } targetPattern && !IsKnownPatternName(config, targetPattern))
                        Status.Line(StatusKind.Caution, $"「{targetPattern}」已不存在，请重新配置此触发器。");
                }
                DrawToyTriggerForm();
            },
            () => toyTriggerList.Selected != NewTriggerKey && ToyTriggerDraftDiffers(),
            item =>
            {
                ResetToyTriggerDraft();
                if (config.ToyTriggerRules.FirstOrDefault(r => $"trigger:{r.Id}" == item?.Key) is { } rule)
                    LoadToyTriggerDraft(rule);
            },
            "暂无触发器，点击「+ 新建」添加。");
    }

    private readonly ListDetail toyTriggerList = new();
    private const string NewTriggerKey = "new:trigger";

    /// Compares through a scratch rule built from the draft, so every field counts.
    private bool ToyTriggerDraftDiffers()
    {
        if (editingToyTriggerId is not { } id || plugin.Configuration.ToyTriggerRules.FirstOrDefault(r => r.Id == id) is not { } rule)
            return false;
        var draft = new ToyTriggerRule();
        ApplyToyTriggerDraft(draft);
        return DescribeTrigger(draft, full: true) != DescribeTrigger(rule, full: true) || draft.CooldownSeconds != rule.CooldownSeconds;
    }

    private void DrawToyTriggerForm()
    {
        var config = plugin.Configuration;
        ImGui.Spacing();
        var editingRule = editingToyTriggerId is { } editingId ? config.ToyTriggerRules.FirstOrDefault(r => r.Id == editingId) : null;
        if (editingToyTriggerId is not null && editingRule is null)
            ResetToyTriggerDraft();
        IconGlyph.WrappedDisabled(editingRule is null ? "新建触发器" : "编辑触发器");
        ImGui.Spacing();
        var kindNames = new[] { "生命值低于指定百分比", "受击（任意伤害）", "限制开始生效", "对你施放技能", "对你使用情感动作" };
        var kindIndex = (int)toyTriggerKindInput;
        ItemWidth(220);
        if (ImGui.Combo("条件##toyTriggerKind", ref kindIndex, kindNames, kindNames.Length))
            toyTriggerKindInput = (ToyTriggerKind)kindIndex;
        IconGlyph.HelpMarker("触发条件。仅在你的客户端运行。");

        if (toyTriggerKindInput == ToyTriggerKind.HealthPercent)
        {
            ItemWidth(120);
            ImGui.SliderInt("阈值 %##toyTriggerHealth", ref toyTriggerHealthThresholdInput, 1, 100);
            IconGlyph.HelpMarker("生命值降至此比例时触发。需先回升至阈值以上，才能再次触发。");
        }
        else if (toyTriggerKindInput == ToyTriggerKind.RestrictionActive)
        {
            var restrictionNames = Enum.GetValues<RestraintRuleKind>().Select(CommandPresentation.RuleName).ToArray();
            var restrictionIndex = (int)toyTriggerRestrictionKindInput;
            ItemWidth(200);
            if (ImGui.Combo("限制##toyTriggerRestriction", ref restrictionIndex, restrictionNames, restrictionNames.Length))
                toyTriggerRestrictionKindInput = (RestraintRuleKind)restrictionIndex;
            IconGlyph.HelpMarker("此限制开始对你生效时触发。");
        }
        else if (toyTriggerKindInput == ToyTriggerKind.PlayerDamage)
        {
            IconGlyph.WrappedDisabled("受到伤害时触发。在下方添加玩家可限制伤害来源。");
            DrawToyTriggerSourcePlayers();
        }
        else if (toyTriggerKindInput == ToyTriggerKind.SpellCastOnYou)
        {
            IconGlyph.WrappedDisabled("玩家对你使用技能时触发。可在下方限定职业或技能。");
            DrawToySpellJobFilter();
            DrawToySpellActionFilter();
            DrawToyTriggerSourcePlayers();
        }
        else
        {
            IconGlyph.WrappedDisabled("玩家对你使用情感动作时触发。可在下方限定动作或玩家。");
            DrawToyEmoteFilter();
            DrawToyTriggerSourcePlayers();
        }

        ImGui.Checkbox("使用指定模式（替代固定强度）##toyTriggerUsePattern", ref toyTriggerUsePatternInput);
        IconGlyph.HelpMarker("关闭时进行普通振动，开启时播放指定模式。");
        var patternMissing = false;
        if (toyTriggerUsePatternInput)
        {
            if (toyTriggerPatternNameInput.Trim().Length == 0)
                toyTriggerPatternNameInput = ToyControlCommand.BuiltInPatternNames[0];
            patternMissing = !IsKnownPatternName(config, toyTriggerPatternNameInput.Trim());
            DrawToyTriggerPatternCombo(config, patternMissing);
            IconGlyph.HelpMarker("选择内置模式（weak、medium、strong、intense、pulse）或自己保存的模式。");
        }
        else
        {
            ItemWidth(140);
            ImGui.SliderInt("强度##toyTriggerIntensity", ref toyTriggerIntensityInput, 0, 100, "%d%%");
            IconGlyph.HelpMarker("触发时的振动强度。");

            ImGui.Checkbox("持续时间##toyTriggerHasDuration", ref toyTriggerHasDurationInput);
            IconGlyph.HelpMarker("振动持续时间。未勾选时使用默认时限。");
            if (toyTriggerHasDurationInput)
            {
                ImGui.SameLine();
                ItemWidth(120);
                ImGui.SliderInt("秒##toyTriggerDuration", ref toyTriggerDurationSecondsInput, 1, ToyControlCommand.MaxDurationSeconds);
            }
        }

        ItemWidth(120);
        ImGui.SliderInt("冷却时间（秒）##toyTriggerCooldown", ref toyTriggerCooldownInput, 2, 300);
        IconGlyph.HelpMarker("两次触发之间的最短间隔，至少 2 秒。");

        ImGui.Spacing();
        if (editingRule is not null)
        {
            using (ImRaii.Disabled(patternMissing))
            {
                if (ImGui.Button("保存触发器##toyTrigger"))
                {
                    ApplyToyTriggerDraft(editingRule);
                    config.Save();
                    LoadToyTriggerDraft(editingRule);
                }
            }
            DrawMissingPatternTooltip(patternMissing);
            ContinueRowOrWrap(ButtonWidth("取消"));
            if (ImGui.Button("取消##toyTrigger"))
                LoadToyTriggerDraft(editingRule);
        }
        else
        {
            using (ImRaii.Disabled(patternMissing))
            {
                if (ImGui.Button("添加触发器##toyTrigger"))
                {
                    var rule = new ToyTriggerRule { Enabled = true };
                    ApplyToyTriggerDraft(rule);
                    config.ToyTriggerRules.Add(rule);
                    config.Save();
                    LoadToyTriggerDraft(rule);
                    toyTriggerList.Select($"trigger:{rule.Id}");
                }
            }
            DrawMissingPatternTooltip(patternMissing);
        }
    }

    private static void DrawMissingPatternTooltip(bool patternMissing)
    {
        if (patternMissing && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("请选择已有模式。");
    }

    /// Stores the picked name, so a renamed pattern keeps working through the existing rename handling.
    private void DrawToyTriggerPatternCombo(PluginConfig config, bool missing)
    {
        var current = toyTriggerPatternNameInput.Trim();
        var preview = missing ? $"{current}（缺失）" : current;
        ItemWidth(180);
        if (missing)
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.Caution);
        var open = ImGui.BeginCombo("模式##toyTriggerPattern", preview);
        if (missing)
            ImGui.PopStyleColor();
        if (!open)
            return;
        foreach (var name in ToyControlCommand.BuiltInPatternNames)
        {
            if (ImGui.Selectable($"{name}##toyTriggerBuiltIn_{name}", string.Equals(name, current, StringComparison.OrdinalIgnoreCase)))
                toyTriggerPatternNameInput = name;
        }
        if (config.ToyPatterns.Count > 0)
            ImGui.Separator();
        for (var i = 0; i < config.ToyPatterns.Count; i++)
        {
            var name = config.ToyPatterns[i].Name;
            if (ImGui.Selectable($"{name}##toyTriggerSaved_{i}", string.Equals(name, current, StringComparison.OrdinalIgnoreCase)))
                toyTriggerPatternNameInput = name;
        }
        ImGui.EndCombo();
    }

    /// Keeps the rule's Id and Enabled state so the evaluator's cooldown tracking carries over.
    private void ApplyToyTriggerDraft(ToyTriggerRule rule)
    {
        rule.Kind = toyTriggerKindInput;
        rule.HealthPercentThreshold = toyTriggerHealthThresholdInput;
        rule.RestrictionKind = toyTriggerRestrictionKindInput;
        rule.SpellJobIds = toyTriggerSpellJobIdsInput.ToList();
        rule.SpellActionIds = toyTriggerSpellActionIdsInput.ToList();
        rule.EmoteIds = toyTriggerEmoteIdsInput.ToList();
        rule.SourcePlayers = toyTriggerSourcePlayersInput.ToList();
        rule.IntensityPercent = toyTriggerUsePatternInput ? null : toyTriggerIntensityInput;
        rule.PatternName = toyTriggerUsePatternInput ? toyTriggerPatternNameInput.Trim() : null;
        rule.DurationSeconds = toyTriggerUsePatternInput || !toyTriggerHasDurationInput ? null : toyTriggerDurationSecondsInput;
        rule.CooldownSeconds = Math.Max(2, toyTriggerCooldownInput);
    }

    private void LoadToyTriggerDraft(ToyTriggerRule rule)
    {
        editingToyTriggerId = rule.Id;
        toyTriggerKindInput = rule.Kind;
        toyTriggerHealthThresholdInput = rule.HealthPercentThreshold;
        toyTriggerRestrictionKindInput = rule.RestrictionKind;
        toyTriggerSpellJobIdsInput.Clear();
        toyTriggerSpellJobIdsInput.UnionWith(rule.SpellJobIds);
        toyTriggerSpellActionIdsInput.Clear();
        toyTriggerSpellActionIdsInput.UnionWith(rule.SpellActionIds);
        toyTriggerEmoteIdsInput.Clear();
        toyTriggerEmoteIdsInput.UnionWith(rule.EmoteIds);
        toyTriggerSourcePlayersInput.Clear();
        toyTriggerSourcePlayersInput.AddRange(rule.SourcePlayers);
        toyTriggerSpellJobSearch = "";
        toyTriggerSpellActionSearch = "";
        toyTriggerEmoteSearch = "";
        toyTriggerSourcePlayerInput = "";
        toyTriggerUsePatternInput = rule.PatternName is { Length: > 0 };
        toyTriggerPatternNameInput = rule.PatternName ?? "";
        toyTriggerIntensityInput = rule.IntensityPercent ?? 50;
        toyTriggerHasDurationInput = rule.DurationSeconds is not null;
        toyTriggerDurationSecondsInput = rule.DurationSeconds ?? 10;
        toyTriggerCooldownInput = rule.CooldownSeconds;
    }

    private void ResetToyTriggerDraft()
    {
        editingToyTriggerId = null;
        toyTriggerKindInput = ToyTriggerKind.HealthPercent;
        toyTriggerHealthThresholdInput = 50;
        toyTriggerRestrictionKindInput = RestraintRuleKind.Gagged;
        toyTriggerSpellJobIdsInput.Clear();
        toyTriggerSpellActionIdsInput.Clear();
        toyTriggerEmoteIdsInput.Clear();
        toyTriggerSourcePlayersInput.Clear();
        toyTriggerSpellJobSearch = "";
        toyTriggerSpellActionSearch = "";
        toyTriggerEmoteSearch = "";
        toyTriggerSourcePlayerInput = "";
        toyTriggerUsePatternInput = false;
        toyTriggerPatternNameInput = "";
        toyTriggerIntensityInput = 50;
        toyTriggerHasDurationInput = false;
        toyTriggerDurationSecondsInput = 10;
        toyTriggerCooldownInput = 5;
    }

    /// Checking none means "any emote".
    private void DrawToyEmoteFilter()
    {
        ItemWidth(200);
        ImGui.InputTextWithHint("##toyTriggerEmoteSearch", "筛选情感动作…", ref toyTriggerEmoteSearch, 32);
        IconGlyph.HelpMarker("选择能触发此规则的情感动作。全部不选时，任何对你使用的情感动作均可触发。");
        if (toyTriggerEmoteIdsInput.Count > 0)
        {
            ContinueRowOrWrap(ButtonWidth("清除"));
            if (ImGui.Button("清除##toyTriggerEmotes"))
                toyTriggerEmoteIdsInput.Clear();
        }

        using var _ = ImRaii.Child("toyTriggerEmoteList", new Vector2(0, Scaled(110)), true);
        var search = toyTriggerEmoteSearch.Trim();
        foreach (var emote in Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>()
                     .Where(e => e.RowId > 0 && e.Name.ExtractText().Length > 0)
                     .Select(e => (e.RowId, Name: e.Name.ExtractText(), Command: e.TextCommand.ValueNullable?.Command.ExtractText() ?? ""))
                     .Where(e => search.Length == 0 || e.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || e.Command.Contains(search, StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(e => toyTriggerEmoteIdsInput.Contains(e.RowId))
                     .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var isChecked = toyTriggerEmoteIdsInput.Contains(emote.RowId);
            var label = emote.Command.Length > 0 ? $"{emote.Name} ({emote.Command})" : emote.Name;
            if (ImGui.Checkbox($"{label}##toyTriggerEmote{emote.RowId}", ref isChecked))
            {
                if (isChecked) toyTriggerEmoteIdsInput.Add(emote.RowId);
                else toyTriggerEmoteIdsInput.Remove(emote.RowId);
            }
        }
    }

    private void DrawToyTriggerSourcePlayers()
    {
        Section.SubHeading("仅限以下玩家");
        IconGlyph.HelpMarker("留空表示任何人。「Name Surname」匹配所有服务器，附加 @World 可限定服务器。");

        foreach (var entry in toyTriggerSourcePlayersInput.ToList())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(entry);
            ContinueRowOrWrap(ButtonWidth("移除"));
            if (ImGui.Button($"移除##toyTriggerSource{entry}"))
                toyTriggerSourcePlayersInput.Remove(entry);
        }

        void AddPlayer(string value)
        {
            var trimmed = value.Trim();
            if (trimmed.Length > 0 && !toyTriggerSourcePlayersInput.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                toyTriggerSourcePlayersInput.Add(trimmed);
        }

        ItemWidth(220);
        var submitted = ImGui.InputTextWithHint("##toyTriggerSourceInput", "Name Surname[@World]", ref toyTriggerSourcePlayerInput, 64, ImGuiInputTextFlags.EnterReturnsTrue);
        ContinueRowOrWrap(ButtonWidth("添加"));
        if ((ImGui.Button("添加##toyTriggerSource") || submitted) && toyTriggerSourcePlayerInput.Trim().Length > 0)
        {
            AddPlayer(toyTriggerSourcePlayerInput);
            toyTriggerSourcePlayerInput = "";
        }

        var target = Plugin.TargetManager.Target as Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter;
        using (ImRaii.Disabled(target is null))
        {
            if (ImGui.Button("添加当前目标##toyTriggerSource") && target is not null)
                AddPlayer($"{target.Name.TextValue}@{target.HomeWorld.ValueNullable?.Name.ExtractText()}");
        }
        if (target is null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("请先选中一名玩家角色。");

        foreach (var pairing in plugin.Configuration.ActivePairings)
        {
            var peer = $"{pairing.PeerName}@{pairing.PeerWorld}";
            if (toyTriggerSourcePlayersInput.Contains(peer, StringComparer.OrdinalIgnoreCase)) continue;
            var label = $"添加 {pairing.PeerName}";
            ContinueRowOrWrap(ButtonWidth(label));
            if (ImGui.Button($"{label}##toyTriggerSourcePeer{pairing.Id}"))
                AddPlayer(peer);
        }
    }

    /// Checking none means "any job".
    private void DrawToySpellJobFilter()
    {
        ItemWidth(200);
        ImGui.InputTextWithHint("##toyTriggerSpellJobSearch", "筛选职业…", ref toyTriggerSpellJobSearch, 32);
        IconGlyph.HelpMarker("选择施放者的职业。全部不选时匹配所有职业。");

        using var _ = ImRaii.Child("toyTriggerSpellJobList", new Vector2(0, Scaled(90)), true);
        var search = toyTriggerSpellJobSearch.Trim();
        foreach (var job in Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>()
                     .Where(j => j.RowId > 0 && j.Role > 0 && j.Abbreviation.ExtractText().Length > 0)
                     .Where(j => search.Length == 0 || j.Name.ExtractText().Contains(search, StringComparison.OrdinalIgnoreCase) || j.Abbreviation.ExtractText().Contains(search, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(j => j.Abbreviation.ExtractText()))
        {
            var isChecked = toyTriggerSpellJobIdsInput.Contains(job.RowId);
            if (ImGui.Checkbox($"{job.Abbreviation.ExtractText()} - {job.Name.ExtractText()}##toyTriggerSpellJob{job.RowId}", ref isChecked))
            {
                if (isChecked) toyTriggerSpellJobIdsInput.Add(job.RowId);
                else toyTriggerSpellJobIdsInput.Remove(job.RowId);
            }
        }
    }

    /// Thousands of rows, so it needs search text first (capped at 100). Checking none means "any action".
    private void DrawToySpellActionFilter()
    {
        ItemWidth(200);
        ImGui.InputTextWithHint("##toyTriggerSpellActionSearch", "搜索技能或魔法名称…", ref toyTriggerSpellActionSearch, 32);
        IconGlyph.HelpMarker("选择触发此规则的技能。全部不选时匹配任意技能。可输入名称搜索。");

        var search = toyTriggerSpellActionSearch.Trim();
        if (search.Length == 0)
        {
            foreach (var actionId in toyTriggerSpellActionIdsInput.ToList())
            {
                var selectedName = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(actionId)?.Name.ExtractText() ?? actionId.ToString();
                TextWithActions($"已选：{selectedName}", ButtonWidth("移除"));
                if (ImGui.Button($"移除##toyTriggerSpellAction{actionId}"))
                    toyTriggerSpellActionIdsInput.Remove(actionId);
            }
            return;
        }

        using var _ = ImRaii.Child("toyTriggerSpellActionList", new Vector2(0, Scaled(90)), true);
        foreach (var action in Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()
                     .Where(a => a.IsPlayerAction && a.Name.ExtractText().Contains(search, StringComparison.OrdinalIgnoreCase))
                     .Take(100))
        {
            var isChecked = toyTriggerSpellActionIdsInput.Contains(action.RowId);
            if (ImGui.Checkbox($"{action.Name.ExtractText()}##toyTriggerSpellAction{action.RowId}", ref isChecked))
            {
                if (isChecked) toyTriggerSpellActionIdsInput.Add(action.RowId);
                else toyTriggerSpellActionIdsInput.Remove(action.RowId);
            }
        }
    }

    private static bool IsKnownPatternName(PluginConfig config, string name) =>
        ToyControlCommand.IsBuiltInPattern(name) ||
        config.ToyPatterns.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string DescribeTrigger(ToyTriggerRule rule, bool full = false)
    {
        var condition = rule.Kind switch
        {
            ToyTriggerKind.HealthPercent => $"生命值 ≤ {rule.HealthPercentThreshold}%",
            ToyTriggerKind.PlayerDamage => "受击",
            ToyTriggerKind.RestrictionActive => $"{CommandPresentation.RuleName(rule.RestrictionKind)} 项生效中",
            ToyTriggerKind.SpellCastOnYou => DescribeSpellFilter(rule, full),
            ToyTriggerKind.EmoteOnYou => DescribeEmoteFilter(rule, full),
            _ => rule.Kind.ToString(),
        };
        if ((rule.Kind is ToyTriggerKind.PlayerDamage or ToyTriggerKind.SpellCastOnYou or ToyTriggerKind.EmoteOnYou) && rule.SourcePlayers.Count > 0)
            condition += $" 来自 {(!full && rule.SourcePlayers.Count > 2 ? $"{rule.SourcePlayers.Count} 名玩家" : string.Join(", ", rule.SourcePlayers))}";
        var action = rule.PatternName is { Length: > 0 } name ? $"模式「{name}」" : $"{rule.IntensityPercent ?? 0}% 强度振动{(rule.DurationSeconds is { } d ? $" 持续 {d} 秒" : "")}";
        return $"{condition} → {action}（冷却 {rule.CooldownSeconds} 秒）";
    }

    private static string DescribeEmoteFilter(ToyTriggerRule rule, bool full)
    {
        if (rule.EmoteIds.Count == 0)
            return "任意对你使用的情感动作";
        if (!full && rule.EmoteIds.Count > 3)
            return $"对你使用情感动作（{rule.EmoteIds.Count} 个动作）";
        return $"对你使用情感动作（{string.Join(", ", rule.EmoteIds.Select(id => Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>().GetRowOrDefault(id)?.Name.ExtractText() ?? id.ToString()))}）";
    }

    /// `full` lists every one, for the hover tooltip.
    private static string DescribeSpellFilter(ToyTriggerRule rule, bool full = false)
    {
        const int maxListed = 3;
        if (rule.SpellJobIds.Count == 0 && rule.SpellActionIds.Count == 0)
            return "任意对你施放的技能";

        var jobs = rule.SpellJobIds.Count == 0 ? "任意职业" :
            !full && rule.SpellJobIds.Count > maxListed ? $"{rule.SpellJobIds.Count} 个职业" :
            string.Join('/', rule.SpellJobIds.Select(id => Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().GetRowOrDefault(id)?.Abbreviation.ExtractText() ?? id.ToString()));
        var actions = rule.SpellActionIds.Count == 0 ? "任意技能" :
            !full && rule.SpellActionIds.Count > maxListed ? $"{rule.SpellActionIds.Count} 项操作" :
            string.Join(", ", rule.SpellActionIds.Select(id => Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(id)?.Name.ExtractText() ?? id.ToString()));
        return $"对你施放技能（{jobs}，{actions}）";
    }

    private void DrawToyControlQuickSection(bool canSend)
    {
        IconGlyph.WrappedDisabled($"命令最长运行 {ToyControlCommand.MaxDurationSeconds} 秒。");

        using (Section.Begin("toyQuickStatus", "状态"))
            ToyStatusView.DrawOwner(plugin.OwnerToyStatus.ForActivePairing, plugin.OwnerToyStatus.MarkForActivePairing, plugin.Configuration.GetActivePairing()?.PeerName ?? "你的服从者");

        var vibrateBox = Section.Begin("toyQuickVibrate", "振动");
        ItemWidth(200);
        ImGui.SliderInt("强度##toyControl", ref toyVibrateIntensity, 0, 100, "%d%%");

        if (ImGui.Checkbox("永久（直到停止）##toyControlPermanent", ref toyVibrateIsPermanent) && toyVibrateIsPermanent)
            toyVibrateHasDuration = false;
        if (toyVibrateIsPermanent)
            IconGlyph.WrappedDisabled("仍受服从者设置的永久模式安全时限约束。");
        else
        {
            ImGui.Checkbox("持续时间##toyControlHasDuration", ref toyVibrateHasDuration);
            if (toyVibrateHasDuration)
            {
                ImGui.SameLine();
                ItemWidth(120);
                ImGui.SliderInt("秒##toyControlDuration", ref toyVibrateDurationSeconds, 1, ToyControlCommand.MaxDurationSeconds);
            }
        }

        var duration = toyVibrateIsPermanent ? ToyDuration.Permanent : toyVibrateHasDuration ? ToyDuration.Bounded(toyVibrateDurationSeconds) : ToyDuration.Unspecified;
        var vibrateCommand = ToyControlCommand.BuildVibrateCommand(toyVibrateIntensity, duration);
        SendButton.Draw(plugin, new SendSpec("toyControlVibrate", "发送振动命令") { Command = vibrateCommand });
        vibrateBox.Dispose();

        var patternsBox = Section.Begin("toyQuickPatterns", "模式与停止");
        for (var i = 0; i < ToyControlCommand.BuiltInPatternNames.Count; i++)
        {
            var name = ToyControlCommand.BuiltInPatternNames[i];
            var label = char.ToUpperInvariant(name[0]) + name[1..];
            if (i > 0) ContinueRowOrWrap(ButtonWidth(label));
            SendButton.Draw(plugin, new SendSpec($"toyControl{label}", label) { Command = ToyControlCommand.BuildPatternCommand(name) });
        }

        ImGui.Spacing();
        SendButton.Draw(plugin, new SendSpec("toyControlStop", "发送停止命令") { Command = ToyControlCommand.BuildStopCommand() });
        patternsBox.Dispose();

        using (Section.Begin("toyQuickCustomPatterns"))
            DrawToyPatternEditor(canSend);
    }
}
