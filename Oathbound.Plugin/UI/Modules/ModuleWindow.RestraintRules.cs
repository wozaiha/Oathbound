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
    private static readonly string[] PoseNames = ["席地坐下", "坐下", "小憩"];

    private sealed class RestraintRuleEditState
    {
        public bool ForcedPose;
        public int PoseIndex;
        public bool ForcedPoseIsMod;
        public string? ForcedPoseAnimationId;
        public bool WalkOnly;
        public bool ActionBlock;
        public bool Gagged;
        public string? GagAnimationId;
        public string? GagCustomizePresetId;
        public string? GagCustomizePresetLabel;
        public GagLevel GagLevel;
        public bool Blindfolded;
        public BlindfoldLevel BlindfoldLevel;
        public bool ArmsCuffed;
        public string? ArmsCuffedAnimationId;
        public bool LegsCuffed;
        public string? LegsCuffedAnimationId;
        public bool FullBodyCuffed;
        public string? FullBodyCuffedAnimationId;
        /// Device and mod restraints only; a rules-only restraint's cuffs are always drawn.
        public bool ArmsCuffedDrawn;
        public bool LegsCuffedDrawn;
        public bool FullBodyCuffedDrawn;
    }

    private static bool DrawRedrawOnApply(string id, ref bool redraw)
    {
        var changed = ImGui.Checkbox($"应用时重绘##redraw_{id}", ref redraw);
        IconGlyph.HelpMarker("无论是否启用「模组变更后重绘」，戴上和移除束缚时都会重绘角色。如果模组或动画必须重绘才能显示，请启用此项。每次重绘都会让同步插件重新发送角色数据。");
        return changed;
    }

    private const string OwnerRedrawHelp = "戴上和移除束缚时重绘服从者的角色。如果模组或动画必须重绘才能显示，请启用此项。每次重绘都会让同步插件重新发送角色数据。旧版插件会忽略此项。";

    /// The saved command carries the request, so it's rebuilt as soon as the box changes.
    private void DrawOwnerRedraw(QuickCommand cmd)
    {
        var redraw = cmd.RestraintRedraw;
        var changed = ImGui.Checkbox($"应用时重绘##ownerRedraw_{cmd.Label}", ref redraw);
        IconGlyph.HelpMarker(OwnerRedrawHelp);
        if (!changed)
            return;
        cmd.RestraintRedraw = redraw;
        if (cmd.RestraintRules is { Count: > 0 } rules && !RestraintPieces.IsPickAtSend(cmd))
            cmd.Command = cmd.RestraintCatalogId is { } catalogId && cmd.RestraintItemId is { } itemId
                ? RestraintCommand.BuildCatalogLockCommand(catalogId, cmd.Label, itemId, rules, redraw)
                : RestraintCommand.BuildLockCommand(cmd.Label, rules, redraw);
        plugin.Configuration.Save();
    }

    private static string PoseName(int poseModeId) => poseModeId is >= 1 and <= 3 ? PoseNames[poseModeId - 1] : "未知";

    private static bool HasAnyRule(RestraintRuleEditState edit) =>
        edit.ForcedPose || edit.WalkOnly || edit.ActionBlock || edit.Gagged || edit.Blindfolded || edit.ArmsCuffed || edit.LegsCuffed || edit.FullBodyCuffed;

    /// Gagged's animation stays optional: its chat garble applies on its own. So do a rules-only restraint's cuff
    /// animations, since its cuffs are drawn.
    private bool BoundAnimationsConfigured(RestraintRuleEditState edit, bool rulesOnly = false)
    {
        bool Contains(string id) => ResolveOwnerModeView()
            ? plugin.Configuration.PeerGestureCatalog.ContainsKey(id)
            : plugin.Configuration.GestureMapping.LocalCatalog.ContainsKey(id);
        bool Valid(bool enabled, string? id) => !enabled || id is not null && Contains(id);
        bool ValidCuff(bool enabled, string? id) => rulesOnly && id is null || Valid(enabled, id);
        return ValidCuff(edit.ArmsCuffed, edit.ArmsCuffedAnimationId)
            && ValidCuff(edit.LegsCuffed, edit.LegsCuffedAnimationId)
            && ValidCuff(edit.FullBodyCuffed, edit.FullBodyCuffedAnimationId)
            && Valid(edit.ForcedPose && edit.ForcedPoseIsMod, edit.ForcedPoseAnimationId);
    }

    private static readonly string[] ForcedPoseSourceNames = ["原版姿势", "动画模组"];

    /// `allowCustomizePreset` is only for the Sub's own editors - only the Sub's client can list their profiles.
    /// `rulesOnly` makes the cuffs drawn, with an optional animation. `forOwner` words the help for an Owner editing their
    /// Sub's restraint.
    private void DrawRestraintRuleCheckboxes(RestraintRuleEditState edit, string idSuffix, bool forOwner, bool allowCustomizePreset = false, bool rulesOnly = false)
    {
        var whom = forOwner ? "你的服从者" : "你";
        var whose = forOwner ? "服从者的" : "你的";
        void Cuff(string label, ref bool enabled, ref bool drawn, string? animationId, Action<string?> setAnimation, string cuffSuffix, string help)
        {
            if (rulesOnly)
            {
                ImGui.Checkbox($"{label}（绘制）##{idSuffix}{cuffSuffix}", ref enabled);
                IconGlyph.HelpMarker($"为{whom}绘制镣铐，直到解除。{help} 也可同时保持指定动画。");
                if (enabled)
                {
                    ImGui.Indent();
                    DrawAnimationChooser(animationId, id => setAnimation(id), $"{idSuffix}{cuffSuffix}", () => setAnimation(null));
                    ImGui.Unindent();
                }
            }
            else
            {
                DrawBoundAnimationPicker(label, ref enabled, animationId, id => setAnimation(id), $"{idSuffix}{cuffSuffix}");
                IconGlyph.HelpMarker($"让{whom}保持指定动画直到解除。{help}");
                if (enabled)
                {
                    ImGui.Indent();
                    ImGui.Checkbox($"绘制镣铐##{idSuffix}{cuffSuffix}Drawn", ref drawn);
                    IconGlyph.HelpMarker("同时绘制本规则对应的镣铐和锁链。如果装备已有这些外观，请保持关闭。");
                    ImGui.Unindent();
                }
            }
        }

        var cells = new List<Action>
        {
            () =>
            {
                ImGui.Checkbox($"{CommandPresentation.RuleName(RestraintRuleKind.ForcedPose)}##{idSuffix}", ref edit.ForcedPose);
                IconGlyph.HelpMarker($"让{whom}保持所选姿势或动画，解除前完全禁止移动输入。");
                if (edit.ForcedPose)
                {
                    ImGui.Indent();
                    var sourceIndex = edit.ForcedPoseIsMod ? 1 : 0;
                    if (ImGui.Combo($"来源##{idSuffix}ForcedPose", ref sourceIndex, ForcedPoseSourceNames, ForcedPoseSourceNames.Length))
                        edit.ForcedPoseIsMod = sourceIndex == 1;
                    if (edit.ForcedPoseIsMod)
                        DrawAnimationChooser(edit.ForcedPoseAnimationId, id => edit.ForcedPoseAnimationId = id, $"{idSuffix}ForcedPose");
                    else
                        ImGui.Combo($"姿势##{idSuffix}", ref edit.PoseIndex, PoseNames, PoseNames.Length);
                    ImGui.Unindent();
                }
            },
        };
        cells.Add(() => Cuff(CommandPresentation.RuleName(RestraintRuleKind.ArmsCuffed), ref edit.ArmsCuffed, ref edit.ArmsCuffedDrawn, edit.ArmsCuffedAnimationId, id => edit.ArmsCuffedAnimationId = id,
            "手臂", $"铐住{whose}双腕。"));
        cells.Add(() => Cuff(CommandPresentation.RuleName(RestraintRuleKind.LegsCuffed), ref edit.LegsCuffed, ref edit.LegsCuffedDrawn, edit.LegsCuffedAnimationId, id => edit.LegsCuffedAnimationId = id,
            "腿部", $"铐住{whose}双踝。"));
        cells.Add(() =>
        {
            ImGui.Checkbox($"{CommandPresentation.RuleName(RestraintRuleKind.WalkOnly)}##{idSuffix}", ref edit.WalkOnly);
            IconGlyph.HelpMarker("强制步行，禁止奔跑，仍可控制移动方向。");
        });
        cells.Add(() => DrawGaggedPicker(edit, idSuffix, allowCustomizePreset, forOwner));
        cells.Add(() => Cuff(CommandPresentation.RuleName(RestraintRuleKind.FullBodyCuffed), ref edit.FullBodyCuffed, ref edit.FullBodyCuffedDrawn, edit.FullBodyCuffedAnimationId, id => edit.FullBodyCuffedAnimationId = id,
            "FullBody", $"铐住{whose}双腕和双踝并用锁链连接，禁止移动。"));
        cells.Add(() =>
        {
            ImGui.Checkbox($"{CommandPresentation.RuleName(RestraintRuleKind.ActionBlock)}##{idSuffix}", ref edit.ActionBlock);
            IconGlyph.HelpMarker("解除前无法使用快捷栏动作或技能，不影响移动。");
        });
        cells.Add(() => DrawBlindfoldPicker(edit, idSuffix, forOwner));

        // A table, not legacy Columns: Columns break inside a ListDetail table cell and hide the left column. One row
        // per pair keeps each toggle's dependent controls under it.
        if (!ImGui.BeginTable($"restraintRules_{idSuffix}", 2, ImGuiTableFlags.SizingStretchSame))
            return;
        for (var i = 0; i < cells.Count; i += 2)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            cells[i]();
            ImGui.TableNextColumn();
            if (i + 1 < cells.Count)
                cells[i + 1]();
        }
        ImGui.EndTable();
    }

    private static readonly string[] GagLevelNames = ["重度", "中度", "轻度"];
    /// In BlindfoldLevel order.
    private static readonly string[] BlindfoldLevelNames = ["完全", "重度", "轻度"];

    private static void DrawBlindfoldPicker(RestraintRuleEditState edit, string idSuffix, bool forOwner)
    {
        ImGui.Checkbox($"{CommandPresentation.RuleName(RestraintRuleKind.Blindfolded)}##{idSuffix}", ref edit.Blindfolded);
        IconGlyph.HelpMarker(forOwner
            ? "使服从者屏幕中的游戏画面变暗。聊天、快捷栏等界面仍然可见，始终可以查看并使用安全词。过场动画和集体动作模式中暂停。"
            : "使你的游戏画面变暗。聊天、快捷栏等界面仍然可见，始终可以查看并使用安全词。过场动画和集体动作模式中暂停。");
        if (!edit.Blindfolded)
            return;
        ImGui.Indent();
        var level = (int)edit.BlindfoldLevel;
        ItemWidth(140);
        if (ImGui.Combo($"强度##{idSuffix}BlindfoldLevel", ref level, BlindfoldLevelNames, BlindfoldLevelNames.Length))
            edit.BlindfoldLevel = (BlindfoldLevel)level;
        IconGlyph.HelpMarker($"完全：全黑并隐藏名牌。重度：仅能隐约看到场景，隐藏名牌。轻度：在{(forOwner ? "服从者的" : "你的")}角色周围保留一小片清晰区域。旧版 Oathbound 不支持蒙眼。");
        ImGui.Unindent();
    }

    private void DrawGaggedPicker(RestraintRuleEditState edit, string idSuffix, bool allowCustomizePreset, bool forOwner)
    {
        ImGui.Checkbox($"{CommandPresentation.RuleName(RestraintRuleKind.Gagged)}##{idSuffix}", ref edit.Gagged);
        IconGlyph.HelpMarker(forOwner
            ? "解除前改写服从者实际发出的聊天消息，使文字含混不清。其他人收到的内容也会改变。启用前请阅读 README 的自动化风险章节。"
            : "解除前改写你实际发出的聊天消息，使文字含混不清。其他人收到的内容也会改变。启用前请阅读 README 的自动化风险章节。");
        if (!edit.Gagged)
            return;

        ImGui.Indent();
        var level = (int)edit.GagLevel;
        ItemWidth(140);
        if (ImGui.Combo($"程度##{idSuffix}GagLevel", ref level, GagLevelNames, GagLevelNames.Length))
            edit.GagLevel = (GagLevel)level;
        IconGlyph.HelpMarker("重度：改写所有单词。中度：保留每个单词的首字母和长度。轻度：约每三个较长单词改写一个。旧版 Oathbound 始终使用重度。");
        DrawAnimationChooser(edit.GagAnimationId, id => edit.GagAnimationId = id, $"{idSuffix}口塞", () => edit.GagAnimationId = null);
        if (allowCustomizePreset)
        {
            DrawCustomizePresetChooser(edit.GagCustomizePresetId, edit.GagCustomizePresetLabel, (id, label) =>
            {
                edit.GagCustomizePresetId = id;
                edit.GagCustomizePresetLabel = label;
            }, $"{idSuffix}GagCustomize");
        }
        ImGui.Unindent();
    }

    /// A delegate rather than `ref`, since the picker's callback fires on a later frame.
    private void DrawBoundAnimationPicker(string label, ref bool enabled, string? currentAnimationId, Action<string> onChosen, string idSuffix)
    {
        ImGui.Checkbox($"{label}##{idSuffix}", ref enabled);
        if (!enabled)
            return;

        ImGui.Indent();
        DrawAnimationChooser(currentAnimationId, onChosen, idSuffix);
        ImGui.Unindent();
    }

    private void DrawAnimationChooser(string? currentAnimationId, Action<string> onChosen, string idSuffix, Action? onCleared = null)
    {
        var ownerMode = ResolveOwnerModeView();
        var localCatalog = plugin.Configuration.GestureMapping.LocalCatalog;
        var peerCatalog = plugin.Configuration.PeerGestureCatalog;
        string? chosenLabel = null;
        var chosenMode = "";
        var stale = false;
        if (currentAnimationId is { } id)
        {
            if (ownerMode && peerCatalog.TryGetValue(id, out var peer))
            {
                chosenLabel = CommandPresentation.AnimationDisplayName(peer.GroupName, peer.AnimationName);
                chosenMode = $"{peer.ModName} — {(peer.Trigger is null ? "仅启用选项" : peer.Trigger.Label)}";
            }
            else if (!ownerMode && localCatalog.TryGetValue(id, out var local))
            {
                chosenLabel = CommandPresentation.AnimationDisplayName(local.GroupName, local.AnimationName);
                chosenMode = $"{local.ModName} — {(local.Trigger is null ? "仅启用选项" : local.Trigger.Label)}";
            }
            else
            {
                stale = true;
            }
        }

        var buttonText = stale ? "已缺失，请重新选择…"
            : chosenLabel ?? "选择动画…";
        if (DrawChoiceButton(buttonText, idSuffix, stale))
        {
            if (ownerMode) plugin.AnimationPickerWindow.OpenImportedForRestraint(chosen => onChosen(chosen.Id));
            else plugin.AnimationPickerWindow.OpenForRestraint(chosen => onChosen(chosen.Id));
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(stale ? "扫描目录中已没有此动画，点击重新选择。"
                : chosenLabel is null ? "点击选择动画。"
                : $"{chosenLabel}{(chosenMode.Length > 0 ? $"\n{chosenMode}" : "")}\n\n点击更改。");
        if (onCleared is not null && currentAnimationId is not null)
            DrawChoiceClearButton(idSuffix, onCleared);
    }

    private static bool DrawChoiceButton(string text, string idSuffix, bool warn = false)
    {
        var clearWidth = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X;
        var width = Math.Max(120f, ImGui.GetContentRegionAvail().X - clearWidth);
        if (warn)
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.Caution);
        var clicked = ImGui.Button($"{text}##choice_{idSuffix}", new Vector2(width, 0));
        if (warn)
            ImGui.PopStyleColor();
        return clicked;
    }

    private static void DrawChoiceClearButton(string idSuffix, Action onCleared)
    {
        ImGui.SameLine();
        // IconGlyph.Button's label is only the glyph, so scope its ID - a gag row has two of these.
        ImGui.PushID($"choiceClear_{idSuffix}");
        if (IconGlyph.Button(FontAwesomeIcon.Times, new Vector2(ImGui.GetFrameHeight(), ImGui.GetFrameHeight())))
            onCleared();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("清除");
        ImGui.PopID();
    }

    /// Customize+ profiles are flat and never shared via catalog sync, so there's no Owner mode here.
    private void DrawCustomizePresetChooser(string? currentPresetId, string? currentPresetLabel, Action<string?, string?> onChosen, string idSuffix)
    {
        var blocked = DependencyGates.FeatureBlockedReason(plugin, DependencyId.CustomizePlus);
        var buttonText = currentPresetId is null ? "选择 Customize+ 预设…" : $"C+: {currentPresetLabel ?? currentPresetId}";
        using (ImRaii.Disabled(blocked is not null))
            if (DrawChoiceButton(buttonText, idSuffix))
                plugin.CustomizePresetPickerWindow.Open(profile => onChosen(profile.UniqueId.ToString(), profile.Name));
        if (blocked is not null)
        {
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(blocked);
            Status.Line(StatusKind.Error, blocked);
            return;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(currentPresetId is null ? "可选，点击选择 Customize+ 预设。" : $"Customize+ 预设：{currentPresetLabel ?? currentPresetId}\n\n点击更改。");
        if (currentPresetId is not null)
            DrawChoiceClearButton(idSuffix, () => onChosen(null, null));
    }

    private static void CopyRuleEdit(RestraintRuleEditState source, RestraintRuleEditState target)
    {
        target.ForcedPose = source.ForcedPose;
        target.PoseIndex = source.PoseIndex;
        target.ForcedPoseIsMod = source.ForcedPoseIsMod;
        target.ForcedPoseAnimationId = source.ForcedPoseAnimationId;
        target.WalkOnly = source.WalkOnly;
        target.ActionBlock = source.ActionBlock;
        target.Gagged = source.Gagged;
        target.GagAnimationId = source.GagAnimationId;
        target.GagCustomizePresetId = source.GagCustomizePresetId;
        target.GagCustomizePresetLabel = source.GagCustomizePresetLabel;
        target.GagLevel = source.GagLevel;
        target.Blindfolded = source.Blindfolded;
        target.BlindfoldLevel = source.BlindfoldLevel;
        target.ArmsCuffed = source.ArmsCuffed;
        target.ArmsCuffedAnimationId = source.ArmsCuffedAnimationId;
        target.LegsCuffed = source.LegsCuffed;
        target.LegsCuffedAnimationId = source.LegsCuffedAnimationId;
        target.FullBodyCuffed = source.FullBodyCuffed;
        target.FullBodyCuffedAnimationId = source.FullBodyCuffedAnimationId;
        target.ArmsCuffedDrawn = source.ArmsCuffedDrawn;
        target.LegsCuffedDrawn = source.LegsCuffedDrawn;
        target.FullBodyCuffedDrawn = source.FullBodyCuffedDrawn;
    }

    /// Falls back to the numeric id for sentinel values that don't resolve to a row.
    private static string GetItemName(ulong itemId)
    {
        var row = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault((uint)itemId);
        var name = row?.Name.ExtractText();
        return string.IsNullOrWhiteSpace(name) ? $"物品 #{itemId}" : name;
    }

    /// A restraint mod's piece name for the item, with the game item's name when they differ.
    private static string PieceLabel(ulong itemId, IReadOnlyDictionary<string, string>? pieceNames) =>
        pieceNames is not null && pieceNames.TryGetValue(itemId.ToString(System.Globalization.CultureInfo.InvariantCulture), out var piece)
            ? $"{piece} ({GetItemName(itemId)})"
            : GetItemName(itemId);

    private static RestraintRuleEditState FromRules(List<RestraintRuleAssignment>? rules)
    {
        var edit = new RestraintRuleEditState();
        foreach (var rule in rules ?? [])
        {
            switch (rule.Kind)
            {
                case RestraintRuleKind.ForcedPose:
                    edit.ForcedPose = true;
                    if (rule.PoseModeId == 0)
                    {
                        edit.ForcedPoseIsMod = true;
                        edit.ForcedPoseAnimationId = rule.AnimationId;
                    }
                    else
                    {
                        edit.PoseIndex = Math.Clamp(rule.PoseModeId - 1, 0, PoseNames.Length - 1);
                    }
                    break;
                case RestraintRuleKind.WalkOnly: edit.WalkOnly = true; break;
                case RestraintRuleKind.ActionBlock: edit.ActionBlock = true; break;
                case RestraintRuleKind.Gagged:
                    edit.Gagged = true;
                    edit.GagAnimationId = rule.AnimationId;
                    edit.GagCustomizePresetId = rule.CustomizePresetId;
                    edit.GagCustomizePresetLabel = rule.CustomizePresetLabel;
                    edit.GagLevel = rule.GagLevel;
                    break;
                case RestraintRuleKind.Blindfolded: edit.Blindfolded = true; edit.BlindfoldLevel = rule.BlindfoldLevel; break;
                case RestraintRuleKind.ArmsCuffed: edit.ArmsCuffed = true; edit.ArmsCuffedAnimationId = NullIfBlank(rule.AnimationId); edit.ArmsCuffedDrawn = rule.Drawn; break;
                case RestraintRuleKind.LegsCuffed: edit.LegsCuffed = true; edit.LegsCuffedAnimationId = NullIfBlank(rule.AnimationId); edit.LegsCuffedDrawn = rule.Drawn; break;
                case RestraintRuleKind.FullBodyCuffed: edit.FullBodyCuffed = true; edit.FullBodyCuffedAnimationId = NullIfBlank(rule.AnimationId); edit.FullBodyCuffedDrawn = rule.Drawn; break;
            }
        }
        return edit;
    }

    /// A rules-only restraint's cuffs are always drawn.
    private List<RestraintRuleAssignment> ToRules(RestraintRuleEditState edit, bool rulesOnly = false)
    {
        string? LabelFor(string? id)
        {
            if (id is null) return null;
            if (ResolveOwnerModeView() && plugin.Configuration.PeerGestureCatalog.TryGetValue(id, out var peer))
                return CommandSelector.GestureSelector(peer, plugin.Configuration.PeerGestureCatalog.Values);
            return plugin.Configuration.GestureMapping.LocalCatalog.TryGetValue(id, out var local)
                ? CommandSelector.GestureLabel(local.ModName, local.GroupName, local.AnimationName, local.Trigger) : null;
        }
        var rules = new List<RestraintRuleAssignment>();
        if (edit.ForcedPose && edit.ForcedPoseIsMod)
            rules.Add(new RestraintRuleAssignment { Kind = RestraintRuleKind.ForcedPose, PoseModeId = 0, AnimationId = edit.ForcedPoseAnimationId, AnimationLabel = LabelFor(edit.ForcedPoseAnimationId) });
        else if (edit.ForcedPose)
            rules.Add(new RestraintRuleAssignment { Kind = RestraintRuleKind.ForcedPose, PoseModeId = edit.PoseIndex + 1 });
        if (edit.WalkOnly)
            rules.Add(new RestraintRuleAssignment { Kind = RestraintRuleKind.WalkOnly });
        if (edit.ActionBlock)
            rules.Add(new RestraintRuleAssignment { Kind = RestraintRuleKind.ActionBlock });
        if (edit.Gagged)
        {
            rules.Add(new RestraintRuleAssignment
            {
                Kind = RestraintRuleKind.Gagged,
                AnimationId = edit.GagAnimationId,
                AnimationLabel = LabelFor(edit.GagAnimationId),
                CustomizePresetId = edit.GagCustomizePresetId,
                CustomizePresetLabel = edit.GagCustomizePresetLabel,
                GagLevel = edit.GagLevel,
            });
        }
        if (edit.Blindfolded)
            rules.Add(new RestraintRuleAssignment { Kind = RestraintRuleKind.Blindfolded, BlindfoldLevel = edit.BlindfoldLevel });
        if (edit.ArmsCuffed)
            rules.Add(new RestraintRuleAssignment { Kind = RestraintRuleKind.ArmsCuffed, AnimationId = edit.ArmsCuffedAnimationId, AnimationLabel = LabelFor(edit.ArmsCuffedAnimationId), Drawn = rulesOnly || edit.ArmsCuffedDrawn });
        if (edit.LegsCuffed)
            rules.Add(new RestraintRuleAssignment { Kind = RestraintRuleKind.LegsCuffed, AnimationId = edit.LegsCuffedAnimationId, AnimationLabel = LabelFor(edit.LegsCuffedAnimationId), Drawn = rulesOnly || edit.LegsCuffedDrawn });
        if (edit.FullBodyCuffed)
            rules.Add(new RestraintRuleAssignment { Kind = RestraintRuleKind.FullBodyCuffed, AnimationId = edit.FullBodyCuffedAnimationId, AnimationLabel = LabelFor(edit.FullBodyCuffedAnimationId), Drawn = rulesOnly || edit.FullBodyCuffedDrawn });
        return rules;
    }
}
