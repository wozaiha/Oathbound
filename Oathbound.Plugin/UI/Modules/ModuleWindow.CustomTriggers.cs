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
    private int? ctqLockSeconds;
    private string ctqLockKey = "";
    private StruggleLevel ctqStruggle;

    /// -1 = a moodle from the Sub's library by name.
    private int ctqCustomMoodleIndex = -1;
    private int ctqStrugglePenalty;
    private string ctNewAlias = "";

    private readonly List<CustomTriggerAction> ctDraftActions = new();
    private int ctNewActionKindIndex;
    private string ctTitleText = "";
    private bool ctTitleIsPrefix;

    private Vector3 ctTitleColor = new(1, 1, 1);
    private bool ctTitleHasGlow;

    private Vector3 ctTitleGlow = new(1, 1, 1);
    private int ctOutfitDesignIndex;
    private GestureCatalogEntry? ctSelectedGesture;
    private int ctMoodleStatusIndex;
    private int ctRestraintDeviceIndex;
    private string ctChatText = "";
    private int? editingCustomTriggerIndex;
    private int? editingCustomTriggerActionIndex;

    /// Owner-side ad-hoc Custom Trigger draft. Actions are typed by name, since the Owner can't see the Sub's catalogs.
    private string ctqLabel = "";

    private readonly List<CustomTriggerAction> ctqDraftActions = new();
    private int ctqKindIndex;
    private string ctqTitleText = "";
    private bool ctqTitleIsPrefix;

    private Vector3 ctqTitleColor = new(1, 1, 1);
    private bool ctqTitleHasGlow;

    private Vector3 ctqTitleGlow = new(1, 1, 1);
    private string ctqOutfitName = "";
    private string ctqGestureName = "";
    private string ctqMoodleName = "";
    private string ctqRestraintName = "";
    private string ctqChatText = "";
    private int? editingOwnerActionIndex;
    private QuickCommand? editingOwnerBundle;

    private string commandInput = "";

    /// Each bundled action checks its own permission at apply time; this UI only builds the definition.
    private readonly ListDetail customTriggerListDetail = new();
    private bool creatingCustomTrigger;
    private const string NewCustomTriggerKey = "new:customtrigger";

    private void DrawCustomTriggersModule()
    {
        var config = plugin.Configuration;
        IconGlyph.WrappedDisabled("用一个别名执行多个操作。每项操作仍需单独授权。");

        var triggers = config.Aliases.CustomTriggers;
        var items = triggers.Select((t, i) => new ListDetailItem($"ct:{i}", t.Alias, t.Actions.Count == 1 ? "1 项操作" : $"{t.Actions.Count} 项操作")).ToList();
        if (creatingCustomTrigger)
            items.Add(new ListDetailItem(NewCustomTriggerKey, "新建触发器"));

        using (Section.Begin("customTriggerList", "你的自定义触发器"))
        {
            customTriggerListDetail.Draw("customTriggers", items, DrawCustomTriggerToolbar,
                item => DrawCustomTriggerDetail(config, triggers, item), () => CustomTriggerDirty(triggers),
                item => LoadCustomTriggerDraft(triggers, item), "暂无自定义触发器。点击「+ 新建」创建。");
        }
    }

    private void DrawCustomTriggerToolbar()
    {
        if (!ImGui.Button("+ 新建##customTrigger"))
            return;
        ResetCustomTriggerDraft();
        creatingCustomTrigger = true;
        customTriggerListDetail.Select(NewCustomTriggerKey);
    }

    private void ResetCustomTriggerDraft()
    {
        ctNewAlias = "";
        ctDraftActions.Clear();
        editingCustomTriggerIndex = null;
        editingCustomTriggerActionIndex = null;
    }

    private void LoadCustomTriggerDraft(List<CustomTriggerDefinition> triggers, ListDetailItem? item)
    {
        if (item?.Key == NewCustomTriggerKey)
            return;
        creatingCustomTrigger = false;
        ResetCustomTriggerDraft();
        if (item is null || !int.TryParse(item.Key["ct:".Length..], out var index) || index >= triggers.Count)
            return;
        editingCustomTriggerIndex = index;
        ctNewAlias = triggers[index].Alias;
        ctDraftActions.AddRange(triggers[index].Actions.Select(CloneAction));
    }

    private bool CustomTriggerDirty(List<CustomTriggerDefinition> triggers)
    {
        if (customTriggerListDetail.Selected == NewCustomTriggerKey)
            return ctNewAlias.Trim().Length > 0 || ctDraftActions.Count > 0;
        return editingCustomTriggerIndex is { } index && index < triggers.Count
            && CustomTriggerCommand.BuildCastCommand(ctNewAlias.Trim(), ctDraftActions) != CustomTriggerCommand.BuildCastCommand(triggers[index].Alias, triggers[index].Actions);
    }

    private void DrawCustomTriggerDetail(PluginConfig config, List<CustomTriggerDefinition> triggers, ListDetailItem? item)
    {
        if (item is null)
        {
            IconGlyph.WrappedDisabled("选择触发器，或点击「+ 新建」。");
            return;
        }
        if (item.Key != NewCustomTriggerKey && editingCustomTriggerIndex is { } index && index < triggers.Count)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.AccentHover, triggers[index].Alias);
            ImGui.SameLine();
            if (ConfirmDelete.Button("deleteCustomTrigger", triggers[index].Alias))
            {
                triggers.RemoveAt(index);
                config.Save();
                ResetCustomTriggerDraft();
                customTriggerListDetail.Deleted();
                return;
            }
        }
        DrawCustomTriggerEditor(config, triggers);
    }

    private void DrawCustomTriggerEditor(PluginConfig config, List<CustomTriggerDefinition> triggers)
    {
        using var editorBox = Section.Begin("customTriggerEditor", editingCustomTriggerIndex is null ? "新建触发器" : "编辑触发器");
        ImGui.InputText("别名##newCustomTrigger", ref ctNewAlias, 32);
        IconGlyph.HelpMarker("主人发送此短语后，将按顺序执行下方已授权的操作。");
        DrawReservedWordWarning(ctNewAlias);

        if (ctDraftActions.Count > 0)
        {
            Section.SubHeading("此触发器的操作");
            for (var i = 0; i < ctDraftActions.Count; i++)
            {
                ImGui.PushID($"ctDraftAction_{i}");
                // A restraint action only references a restraint; its rules/moodle are edited in the Restraints tab.
                var editable = ctDraftActions[i].Kind != CustomTriggerActionKind.Restraint;
                DrawActionSummary(ctDraftActions[i], DraftActionButtonsWidth(editable));
                using (ImRaii.Disabled(i == 0))
                    if (ImGui.Button("↑"))
                        MoveDraftAction(ctDraftActions, i, i - 1, ref editingCustomTriggerActionIndex);
                ContinueRowOrWrap(ButtonWidth("↓"));
                using (ImRaii.Disabled(i == ctDraftActions.Count - 1))
                    if (ImGui.Button("↓"))
                        MoveDraftAction(ctDraftActions, i, i + 1, ref editingCustomTriggerActionIndex);
                if (editable)
                {
                    ContinueRowOrWrap(ButtonWidth("编辑"));
                    if (ImGui.Button("编辑"))
                    {
                        LoadSubActionDraft(ctDraftActions[i]);
                        editingCustomTriggerActionIndex = i;
                    }
                }
                ContinueRowOrWrap(ButtonWidth("移除"));
                if (ImGui.Button("移除"))
                {
                    RemoveDraftAction(ctDraftActions, i, ref editingCustomTriggerActionIndex);
                    ImGui.PopID();
                    break;
                }
                ImGui.PopID();
            }
        }

        Section.SubHeading(editingCustomTriggerActionIndex is null ? "添加操作" : "编辑操作");
        var kindNames = Enum.GetNames<CustomTriggerActionKind>();
        ctNewActionKindIndex = Math.Clamp(ctNewActionKindIndex, 0, kindNames.Length - 1);
        ImGui.Combo("操作类型##newCtKind", ref ctNewActionKindIndex, kindNames, kindNames.Length);
        var kind = Enum.Parse<CustomTriggerActionKind>(kindNames[ctNewActionKindIndex]);
        if (editingCustomTriggerActionIndex is not null)
            IconGlyph.WrappedColored(Theme.Accent, "在下方修改参数，然后点击「保存操作」。");

        var kindBlocked = plugin.DependencyStatus.MissingReason(DependencyGates.CustomTriggerPart(kind));
        if (kindBlocked is not null)
            Status.Line(StatusKind.Error, kindBlocked);
        var kindDisabled = ImRaii.Disabled(kindBlocked is not null);

        switch (kind)
        {
            case CustomTriggerActionKind.Title:
                ImGui.InputText("文本##newCtTitle", ref ctTitleText, 64);
                ImGui.Checkbox("前缀##newCtTitle", ref ctTitleIsPrefix);
                ImGui.ColorEdit3("颜色##newCtTitle", ref ctTitleColor);
                DrawGlowPicker("newCtTitle", ref ctTitleHasGlow, ref ctTitleGlow);
                using (ImRaii.Disabled(ctTitleText.Length == 0))
                {
                    if (ImGui.Button($"{(editingCustomTriggerActionIndex is null ? "添加操作" : "保存操作")}##newCtTitleBtn"))
                    {
                        CommitSubAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Title, TitleText = ctTitleText, TitleIsPrefix = ctTitleIsPrefix, TitleColor = ctTitleColor, TitleGlow = ctTitleHasGlow ? ctTitleGlow : null });
                        ctTitleText = "";
                        ctTitleIsPrefix = false;
                        ctTitleColor = new Vector3(1, 1, 1);
                        ctTitleHasGlow = false;
                        ctTitleGlow = new Vector3(1, 1, 1);
                    }
                }
                break;

            case CustomTriggerActionKind.Outfit:
                var designs = config.WardrobeMapping.LocalDesigns.Values.ToList();
                if (designs.Count == 0)
                {
                    DrawGoToSyncTabPrompt("尚未扫描到设计。");
                    break;
                }
                var designNames = designs.Select(d => d.Name).ToArray();
                ctOutfitDesignIndex = Math.Clamp(ctOutfitDesignIndex, 0, designNames.Length - 1);
                ImGui.Combo("设计##newCtOutfit", ref ctOutfitDesignIndex, designNames, designNames.Length);
                if (ImGui.Button($"{(editingCustomTriggerActionIndex is null ? "添加操作" : "保存操作")}##newCtOutfitBtn"))
                {
                    var design = designs[ctOutfitDesignIndex];
                    CommitSubAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Outfit, OutfitDesignId = design.DesignId, OutfitDesignName = design.Name });
                }
                break;

            case CustomTriggerActionKind.Gesture:
                if (ImGui.Button(ctSelectedGesture is null ? "选择动画…##newCtGesture" : $"更换动画…（{ctSelectedGesture.DisplayLabel}）##newCtGesture"))
                    plugin.AnimationPickerWindow.Open(entry => ctSelectedGesture = entry);
                using (ImRaii.Disabled(ctSelectedGesture is null))
                {
                    if (ImGui.Button($"{(editingCustomTriggerActionIndex is null ? "添加操作" : "保存操作")}##newCtGestureBtn") && ctSelectedGesture is { } chosenGesture)
                    {
                        CommitSubAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Gesture, GestureId = chosenGesture.Id, GestureAnimationName = chosenGesture.AnimationName });
                        ctSelectedGesture = null;
                    }
                }
                break;

            case CustomTriggerActionKind.Moodle:
                var statuses = config.MoodlesMapping.LocalCatalog.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
                if (statuses.Count == 0)
                {
                    DrawGoToSyncTabPrompt("尚未扫描到 Moodles 状态。");
                    break;
                }
                var statusNames = statuses.Select(s => MoodlesTextFormat.StripMarkup(s.Name)).ToArray();
                ctMoodleStatusIndex = Math.Clamp(ctMoodleStatusIndex, 0, statusNames.Length - 1);
                ImGui.Combo("状态##newCtMoodle", ref ctMoodleStatusIndex, statusNames, statusNames.Length);
                if (ImGui.Button($"{(editingCustomTriggerActionIndex is null ? "添加操作" : "保存操作")}##newCtMoodleBtn"))
                {
                    var status = statuses[ctMoodleStatusIndex];
                    CommitSubAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Moodle, MoodleStatusId = status.StatusId, MoodleStatusName = status.Name });
                }
                break;

            case CustomTriggerActionKind.Restraint:
                var restraintChoices = config.RestraintMapping.Devices.Values.Select(d => (Id: d.Id, Name: d.Name, CatalogId: "", ItemId: 0UL))
                    .Concat(config.RestraintMapping.ConfiguredMods.Where(x => x.ItemId > 0 && x.Rules.Count > 0)
                        .Select(x => (Id: x.Id, Name: $"{x.Name}（Penumbra）", CatalogId: x.CatalogId, ItemId: x.ItemId!.Value))).ToList();
                if (restraintChoices.Count == 0)
                {
                    IconGlyph.WrappedDisabled("尚无束缚设备，请先在束缚页配置。");
                    break;
                }
                var deviceNames = restraintChoices.Select(d => d.Name).ToArray();
                ctRestraintDeviceIndex = Math.Clamp(ctRestraintDeviceIndex, 0, deviceNames.Length - 1);
                ImGui.Combo("设备##newCtRestraint", ref ctRestraintDeviceIndex, deviceNames, deviceNames.Length);
                IconGlyph.HelpMarker("触发时切换此束缚。");
                if (ImGui.Button($"{(editingCustomTriggerActionIndex is null ? "添加操作" : "保存操作")}##newCtRestraintBtn"))
                {
                    var device = restraintChoices[ctRestraintDeviceIndex];
                    CommitSubAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Restraint, RestraintDeviceId = device.CatalogId.Length == 0 ? device.Id : "", RestraintCatalogId = device.CatalogId, RestraintItemId = device.ItemId, RestraintDeviceName = device.Name });
                }
                break;

            case CustomTriggerActionKind.Chat:
                ImGui.InputText("消息##newCtChat", ref ctChatText, 400);
                IconGlyph.HelpMarker("原样发送输入的内容。可以斜杠命令（如 /sit）或频道前缀（如 /p）开头，否则发送到默认频道。需在设置中单独确认风险并启用自定义聊天消息权限。详见 README 的自动化风险章节。");
                using (ImRaii.Disabled(ctChatText.Trim().Length == 0))
                {
                    if (ImGui.Button($"{(editingCustomTriggerActionIndex is null ? "添加操作" : "保存操作")}##newCtChatBtn"))
                    {
                        CommitSubAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Chat, ChatText = ctChatText });
                        ctChatText = "";
                    }
                }
                break;
        }
        kindDisabled.Dispose();

        ImGui.Spacing();
        ImGui.Separator();
        var duplicateAlias = triggers.Where((_, i) => i != editingCustomTriggerIndex)
            .Any(t => string.Equals(t.Alias, ctNewAlias.Trim(), StringComparison.OrdinalIgnoreCase));
        if (duplicateAlias)
            Status.Line(StatusKind.Caution, "此别名已被其他触发器占用。");
        using (ImRaii.Disabled(ctNewAlias.Trim().Length == 0 || IsReserved(ctNewAlias) || ctDraftActions.Count == 0 || duplicateAlias))
        {
            if (ImGui.Button(editingCustomTriggerIndex is null ? "保存触发器" : "保存更改"))
            {
                var replacement = new CustomTriggerDefinition { Alias = ctNewAlias.Trim(), Actions = ctDraftActions.Select(CloneAction).ToList() };
                int savedIndex;
                if (editingCustomTriggerIndex is { } editIndex && editIndex >= 0 && editIndex < triggers.Count)
                {
                    triggers[editIndex] = replacement;
                    savedIndex = editIndex;
                }
                else
                {
                    triggers.Add(replacement);
                    savedIndex = triggers.Count - 1;
                }
                config.Save();
                creatingCustomTrigger = false;
                customTriggerListDetail.Select($"ct:{savedIndex}");
                LoadCustomTriggerDraft(triggers, new ListDetailItem($"ct:{savedIndex}", replacement.Alias));
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("取消##editCustomTrigger"))
        {
            if (editingCustomTriggerIndex is { } cancelIndex)
                LoadCustomTriggerDraft(triggers, new ListDetailItem($"ct:{cancelIndex}", ""));
            else
            {
                creatingCustomTrigger = false;
                ResetCustomTriggerDraft();
                customTriggerListDetail.Select(null);
            }
        }
    }

    private static string SummarizeCustomTriggerAction(CustomTriggerAction a) => CommandPresentation.Action(a);

    /// With `actionsWidth`, leaves the cursor where that row's buttons go.
    private static void DrawActionSummary(CustomTriggerAction action, float actionsWidth = 0f)
    {
        var summary = SummarizeCustomTriggerAction(action);
        ImGui.Bullet();
        ImGui.SameLine();
        if (actionsWidth > 0f)
            TextWithActions(summary, actionsWidth);
        else
            ImGui.TextWrapped(summary);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(summary);
    }

    private static float DraftActionButtonsWidth(bool editable) =>
        editable ? ActionsWidth("↑", "↓", "编辑", "移除") : ActionsWidth("↑", "↓", "移除");

    private static CustomTriggerAction CloneAction(CustomTriggerAction action) => new()
    {
        Kind = action.Kind,
        TitleText = action.TitleText,
        TitleIsPrefix = action.TitleIsPrefix,
        TitleColor = action.TitleColor,
        OutfitDesignId = action.OutfitDesignId,
        OutfitDesignName = action.OutfitDesignName,
        GestureId = action.GestureId,
        GestureAnimationName = action.GestureAnimationName,
        MoodleStatusId = action.MoodleStatusId,
        MoodleStatusName = action.MoodleStatusName,
        CustomMoodle = action.CustomMoodle?.Clone(),
        RestraintDeviceId = action.RestraintDeviceId,
        RestraintDeviceName = action.RestraintDeviceName,
        RestraintCatalogId = action.RestraintCatalogId,
        RestraintItemId = action.RestraintItemId,
        ChatText = action.ChatText,
    };

    private void CommitSubAction(CustomTriggerAction action)
    {
        if (editingCustomTriggerActionIndex is { } index && index >= 0 && index < ctDraftActions.Count)
            ctDraftActions[index] = action;
        else
            ctDraftActions.Add(action);
        editingCustomTriggerActionIndex = null;
    }

    private void CommitOwnerAction(CustomTriggerAction action)
    {
        if (editingOwnerActionIndex is { } index && index >= 0 && index < ctqDraftActions.Count)
            ctqDraftActions[index] = action;
        else
            ctqDraftActions.Add(action);
        editingOwnerActionIndex = null;
    }

    private static void MoveDraftAction(List<CustomTriggerAction> actions, int from, int to, ref int? editingIndex)
    {
        (actions[from], actions[to]) = (actions[to], actions[from]);
        if (editingIndex == from) editingIndex = to;
        else if (editingIndex == to) editingIndex = from;
    }

    private static void RemoveDraftAction(List<CustomTriggerAction> actions, int index, ref int? editingIndex)
    {
        actions.RemoveAt(index);
        if (editingIndex == index) editingIndex = null;
        else if (editingIndex > index) editingIndex--;
    }

    private void LoadSubActionDraft(CustomTriggerAction action)
    {
        ctNewActionKindIndex = (int)action.Kind;
        ctTitleText = action.TitleText;
        ctTitleIsPrefix = action.TitleIsPrefix;
        ctTitleColor = action.TitleColor;
        ctTitleHasGlow = action.TitleGlow is not null;
        ctTitleGlow = action.TitleGlow ?? new Vector3(1, 1, 1);
        var designs = plugin.Configuration.WardrobeMapping.LocalDesigns.Values.ToList();
        ctOutfitDesignIndex = Math.Max(0, designs.FindIndex(d => d.DesignId == action.OutfitDesignId));
        ctSelectedGesture = plugin.Configuration.GestureMapping.LocalCatalog.Values
            .FirstOrDefault(g => string.Equals(g.Id, action.GestureId, StringComparison.OrdinalIgnoreCase));
        var statuses = plugin.Configuration.MoodlesMapping.LocalCatalog.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        ctMoodleStatusIndex = Math.Max(0, statuses.FindIndex(s => s.StatusId == action.MoodleStatusId));
        var devices = plugin.Configuration.RestraintMapping.Devices.Values.ToList();
        ctRestraintDeviceIndex = Math.Max(0, devices.FindIndex(d => d.Id == action.RestraintDeviceId));
        ctChatText = action.ChatText;
    }

    private void LoadOwnerActionDraft(CustomTriggerAction action)
    {
        ctqKindIndex = (int)action.Kind;
        ctqTitleText = action.TitleText;
        ctqTitleIsPrefix = action.TitleIsPrefix;
        ctqTitleColor = action.TitleColor;
        ctqTitleHasGlow = action.TitleGlow is not null;
        ctqTitleGlow = action.TitleGlow ?? new Vector3(1, 1, 1);
        ctqOutfitName = action.OutfitDesignName;
        ctqGestureName = action.GestureAnimationName;
        ctqMoodleName = MoodlesTextFormat.StripMarkup(action.MoodleStatusName);
        ctqRestraintName = action.RestraintDeviceName;
        ctqChatText = action.ChatText;
    }

    /// Actions are typed by name only: the Owner's install can't see the Sub's catalogs.
    private void DrawCustomTriggerQuickSection(bool canSend)
    {
        IconGlyph.WrappedDisabled("使用服从者提供的名称，将多项操作组合在一起。");

        ItemWidth(220);
        ImGui.InputText("标签##ctqLabel", ref ctqLabel, 32);
        IconGlyph.HelpMarker("仅供你识别此组合，不用于匹配对方的设置。");

        if (ctqDraftActions.Count > 0)
        {
            Section.SubHeading("组合中的操作");
            for (var i = 0; i < ctqDraftActions.Count; i++)
            {
                ImGui.PushID($"ctqDraftAction_{i}");
                // A restraint is edited in the Restraints tab, not from a bundle.
                var editable = ctqDraftActions[i].Kind != CustomTriggerActionKind.Restraint;
                DrawActionSummary(ctqDraftActions[i], DraftActionButtonsWidth(editable));
                using (ImRaii.Disabled(i == 0))
                    if (ImGui.Button("↑"))
                        MoveDraftAction(ctqDraftActions, i, i - 1, ref editingOwnerActionIndex);
                ContinueRowOrWrap(ButtonWidth("↓"));
                using (ImRaii.Disabled(i == ctqDraftActions.Count - 1))
                    if (ImGui.Button("↓"))
                        MoveDraftAction(ctqDraftActions, i, i + 1, ref editingOwnerActionIndex);
                if (editable)
                {
                    ContinueRowOrWrap(ButtonWidth("编辑"));
                    if (ImGui.Button("编辑"))
                    {
                        LoadOwnerActionDraft(ctqDraftActions[i]);
                        editingOwnerActionIndex = i;
                    }
                }
                ContinueRowOrWrap(ButtonWidth("移除"));
                if (ImGui.Button("移除"))
                {
                    RemoveDraftAction(ctqDraftActions, i, ref editingOwnerActionIndex);
                    ImGui.PopID();
                    break;
                }
                ImGui.PopID();
            }
        }

        Section.SubHeading(editingOwnerActionIndex is null ? "添加操作" : "编辑操作");
        var kindNames = Enum.GetNames<CustomTriggerActionKind>();
        ctqKindIndex = Math.Clamp(ctqKindIndex, 0, kindNames.Length - 1);
        ItemWidth(160);
        ImGui.Combo("操作类型##ctqKind", ref ctqKindIndex, kindNames, kindNames.Length);
        var kind = Enum.Parse<CustomTriggerActionKind>(kindNames[ctqKindIndex]);
        if (editingOwnerActionIndex is not null)
            IconGlyph.WrappedColored(Theme.Accent, "在下方修改参数，然后点击「保存」。");

        switch (kind)
        {
            case CustomTriggerActionKind.Title:
                ItemWidth(220);
                ImGui.InputText("文本##ctqTitle", ref ctqTitleText, 64);
                ImGui.Checkbox("前缀##ctqTitle", ref ctqTitleIsPrefix);
                ImGui.ColorEdit3("颜色##ctqTitle", ref ctqTitleColor);
                DrawGlowPicker("ctqTitle", ref ctqTitleHasGlow, ref ctqTitleGlow);
                using (ImRaii.Disabled(ctqTitleText.Trim().Length == 0))
                {
                    if (ImGui.Button($"{(editingOwnerActionIndex is null ? "添加" : "保存")}##ctqTitleBtn"))
                    {
                        CommitOwnerAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Title, TitleText = ctqTitleText.Trim(), TitleIsPrefix = ctqTitleIsPrefix, TitleColor = ctqTitleColor, TitleGlow = ctqTitleHasGlow ? ctqTitleGlow : null });
                        ctqTitleText = "";
                        ctqTitleIsPrefix = false;
                        ctqTitleColor = new Vector3(1, 1, 1);
                        ctqTitleHasGlow = false;
                        ctqTitleGlow = new Vector3(1, 1, 1);
                    }
                }
                break;

            case CustomTriggerActionKind.Outfit:
                ItemWidth(220);
                ImGui.InputText("设计名称##ctqOutfit", ref ctqOutfitName, 32);
                IconGlyph.HelpMarker("请准确输入服从者提供的衣柜设计名称。");
                using (ImRaii.Disabled(ctqOutfitName.Trim().Length == 0))
                {
                    if (ImGui.Button($"{(editingOwnerActionIndex is null ? "添加" : "保存")}##ctqOutfitBtn"))
                    {
                        CommitOwnerAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Outfit, OutfitDesignName = ctqOutfitName.Trim() });
                        ctqOutfitName = "";
                    }
                }
                break;

            case CustomTriggerActionKind.Gesture:
                ItemWidth(220);
                ImGui.InputText("动画名称##ctqGesture", ref ctqGestureName, 32);
                IconGlyph.HelpMarker("请准确输入服从者提供的动画名称。");
                using (ImRaii.Disabled(ctqGestureName.Trim().Length == 0))
                {
                    if (ImGui.Button($"{(editingOwnerActionIndex is null ? "添加" : "保存")}##ctqGestureBtn"))
                    {
                        CommitOwnerAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Gesture, GestureAnimationName = ctqGestureName.Trim() });
                        ctqGestureName = "";
                    }
                }
                break;

            case CustomTriggerActionKind.Moodle:
            {
                // The bundle carries a custom moodle whole, so it keeps working if the saved one is edited or deleted.
                var customs = plugin.Configuration.QuickCommands.CustomMoodles.Where(c => c.CustomMoodle is not null).ToList();
                if (customs.Count > 0)
                {
                    var names = new[] { "服从者的状态效果" }.Concat(customs.Select(c => $"你的状态：{c.Label}")).ToArray();
                    ctqCustomMoodleIndex = Math.Clamp(ctqCustomMoodleIndex, -1, customs.Count - 1);
                    var pick = ctqCustomMoodleIndex + 1;
                    ItemWidth(220);
                    if (ImGui.Combo("状态效果##ctqMoodleSource", ref pick, names, names.Length))
                        ctqCustomMoodleIndex = pick - 1;
                    if (ctqCustomMoodleIndex >= 0)
                    {
                        IconGlyph.HelpMarker("服从者需允许你自定义状态效果。");
                        if (ImGui.Button($"{(editingOwnerActionIndex is null ? "添加" : "保存")}##ctqCustomMoodleBtn"))
                        {
                            var custom = customs[ctqCustomMoodleIndex].CustomMoodle!.Clone();
                            CommitOwnerAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Moodle, MoodleStatusName = custom.Title, CustomMoodle = custom });
                            ctqCustomMoodleIndex = -1;
                        }
                        break;
                    }
                }
                ItemWidth(220);
                ImGui.InputText("状态名称##ctqMoodle", ref ctqMoodleName, 32);
                IconGlyph.HelpMarker("请准确输入服从者提供的 Moodles 状态名称。");
                using (ImRaii.Disabled(ctqMoodleName.Trim().Length == 0))
                {
                    if (ImGui.Button($"{(editingOwnerActionIndex is null ? "添加" : "保存")}##ctqMoodleBtn"))
                    {
                        CommitOwnerAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Moodle, MoodleStatusName = ctqMoodleName.Trim() });
                        ctqMoodleName = "";
                    }
                }
                break;
            }

            case CustomTriggerActionKind.Restraint:
                ItemWidth(220);
                ImGui.InputText("设备名称##ctqRestraint", ref ctqRestraintName, 32);
                IconGlyph.HelpMarker("服从者提供的束缚名称。每次均会施加，需在束缚模块解除。");
                using (ImRaii.Disabled(ctqRestraintName.Trim().Length == 0))
                {
                    if (ImGui.Button($"{(editingOwnerActionIndex is null ? "添加" : "保存")}##ctqRestraintBtn"))
                    {
                        CommitOwnerAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Restraint, RestraintDeviceName = ctqRestraintName.Trim() });
                        ctqRestraintName = "";
                    }
                }
                break;

            case CustomTriggerActionKind.Chat:
                ItemWidth(320);
                ImGui.InputText("消息##ctqChat", ref ctqChatText, 400);
                IconGlyph.HelpMarker("原样发送输入的内容。可以斜杠命令（如 /sit）或频道前缀（如 /p）开头，否则发送到默认频道。服从者需单独确认风险并启用自定义聊天消息权限，详见 README 的自动化风险章节。");
                using (ImRaii.Disabled(ctqChatText.Trim().Length == 0))
                {
                    if (ImGui.Button($"{(editingOwnerActionIndex is null ? "添加" : "保存")}##ctqChatBtn"))
                    {
                        CommitOwnerAction(new CustomTriggerAction { Kind = CustomTriggerActionKind.Chat, ChatText = ctqChatText });
                        ctqChatText = "";
                    }
                }
                break;
        }

        // Only a bundle with a restraint in it has anything to lock.
        var bundleHasRestraint = ctqDraftActions.Any(a => a.Kind == CustomTriggerActionKind.Restraint);
        if (bundleHasRestraint)
        {
            Section.SubHeading("束缚锁");
            // Only a restraint whose rules travel in the bundle has somewhere to carry the setting.
            var carriesRules = ctqDraftActions.Any(a => a.Kind == CustomTriggerActionKind.Restraint && a.RestraintRules is not null);
            var lockSettings = new LockSettings(ctqLockSeconds, ctqLockKey, ctqStruggle, ctqStrugglePenalty);
            if (OwnerLockOption.Draw("ctqCustomTrigger", ref lockSettings, LockKind.Restraint, LockLayout.Stacked,
                    carriesRules ? LockExtras.KeyAndStruggle : LockExtras.Key))
                (ctqLockSeconds, ctqLockKey, ctqStruggle, ctqStrugglePenalty) = (lockSettings.Seconds, lockSettings.Key ?? "", lockSettings.Struggle, lockSettings.PenaltyMinutes);
            if (!carriesRules)
                IconGlyph.WrappedDisabled("仅从服从者同步列表中选择的束缚带有规则，才能允许挣扎。");
        }
        var bundleLockSeconds = bundleHasRestraint ? ctqLockSeconds : null;
        var bundleStruggle = bundleHasRestraint ? ctqStruggle : StruggleLevel.None;
        var bundlePenalty = bundleLockSeconds is null ? 0 : ctqStrugglePenalty;
        var bundleKey = bundleHasRestraint && ctqLockKey.Trim().Length > 0 ? ctqLockKey : null;

        ImGui.Spacing();
        ImGui.Separator();
        if (ctqLabel.Trim().Length > 0 && ctqDraftActions.Count > 0)
        {
            var command = CustomTriggerCommand.BuildCastCommand(ctqLabel.Trim(), ctqDraftActions);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(editingOwnerBundle is null ? "发送或保存此组合：" : "更新已保存的组合：");
            ContinueRowOrWrap(ButtonWidth("发送"));
            SendButton.Draw(plugin, new SendSpec("ctqCustomTrigger", "发送") { Command = OwnerLockOption.Apply(RestraintStruggle.Insert(command, new StruggleSetting(bundleStruggle, bundlePenalty)), bundleLockSeconds, bundleKey), AnchorQuickSend = true });
            ContinueRowOrWrap(ButtonWidth("保存组合"));
            var aliases = plugin.Configuration.QuickCommands.Aliases;
            var stale = editingOwnerBundle is not null && !aliases.Contains(editingOwnerBundle);
            var duplicate = aliases.Any(q => !ReferenceEquals(q, editingOwnerBundle) &&
                (string.Equals(q.Label, ctqLabel.Trim(), StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(q.Command, command, StringComparison.OrdinalIgnoreCase)));
            var safe = CommandSelector.Fits(command);
            using (ImRaii.Disabled(stale || duplicate || !safe))
            {
                if (ImGui.Button($"{(editingOwnerBundle is null ? "保存组合" : "保存更改")}##ctqSave"))
                {
                    if (editingOwnerBundle is null)
                        aliases.Add(new QuickCommand { Label = ctqLabel.Trim(), Command = command, LockSeconds = bundleLockSeconds, LockKey = bundleKey, Struggle = bundleStruggle, StrugglePenaltyMinutes = bundlePenalty });
                    else
                    {
                        editingOwnerBundle.Label = ctqLabel.Trim();
                        editingOwnerBundle.Command = command;
                        editingOwnerBundle.LockSeconds = bundleLockSeconds;
                        editingOwnerBundle.LockKey = bundleKey;
                        editingOwnerBundle.Struggle = bundleStruggle;
                        editingOwnerBundle.StrugglePenaltyMinutes = bundlePenalty;
                    }
                    plugin.Configuration.Save();
                    ClearOwnerBundleDraft();
                }
            }
            if (stale) Status.Line(StatusKind.Caution, "编辑期间此组合已被移除。");
            else if (duplicate) Status.Line(StatusKind.Caution, "标签或命令已被其他组合使用。");
            else if (!safe) Status.Line(StatusKind.Caution, "组合过长，无法发送。");
            ContinueRowOrWrap(ButtonWidth("取消"));
            if (ImGui.Button($"{(editingOwnerBundle is null ? "清空组合" : "取消")}##ctq"))
                ClearOwnerBundleDraft();
        }
        else
        {
            Status.Line(StatusKind.Caution, "发送前请填写标签并添加至少一项操作。");
        }
    }

    private void ClearOwnerBundleDraft()
    {
        ctqDraftActions.Clear();
        ctqLabel = "";
        ctqLockSeconds = null;
        ctqLockKey = "";
        ctqStruggle = StruggleLevel.None;
        ctqStrugglePenalty = 0;
        editingOwnerActionIndex = null;
        editingOwnerBundle = null;
    }

    private void BeginOwnerBundleEdit(QuickCommand command)
    {
        const string prefix = "customtrigger cast ";
        if (!command.Command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !CustomTriggerCommand.TryParseCastCommand(command.Command[prefix.Length..], out var label, out var actions))
            return;

        editingOwnerBundle = command;
        ctqLabel = label;
        ctqLockSeconds = command.LockSeconds;
        ctqLockKey = command.LockKey ?? "";
        ctqStruggle = command.Struggle;
        ctqStrugglePenalty = command.StrugglePenaltyMinutes;
        ctqDraftActions.Clear();
        ctqDraftActions.AddRange(actions.Select(CloneAction));
        editingOwnerActionIndex = null;
    }

    private void DrawFreeformComposer(bool canSend)
    {
        IconGlyph.WrappedDisabled("输入服从者提供的别名或直接命令。点击「添加命令」可保存为按钮。");

        ImGui.InputText("命令", ref commandInput, 96);
        IconGlyph.HelpMarker("输入服从者定义的别名，或直接输入命令：「title create <text>」/「title clear」、「outfit lock <name>」/「outfit unlock」、「gesture <name>」。");

        var composed = plugin.CommandComposer.Compose(commandInput);

        var hasCommand = composed.Length > 0;
        SendButton.Draw(plugin, new SendSpec("freeformComposer", "发送")
        {
            Command = hasCommand ? composed : null,
            BlockedReason = hasCommand ? null : "请先输入别名或命令。",
        });
        ImGui.SameLine();
        var aliasQuick = plugin.Configuration.QuickCommands.Aliases;
        using (ImRaii.Disabled(!hasCommand))
        {
            if (ImGui.Button("添加命令##alias"))
            {
                var text = commandInput.Trim();
                aliasQuick.Add(new QuickCommand { Label = text, Command = text });
                plugin.Configuration.Save();
                commandInput = "";
            }
        }
        IconGlyph.HelpMarker("点击「发送」立即执行，点击「添加命令」保存为按钮。");
    }

    private readonly ListDetail ownerBundleList = new();
    private const string NewBundleKey = "new:bundle";

    private static bool IsBundle(QuickCommand cmd) => cmd.Command.StartsWith("customtrigger cast ", StringComparison.OrdinalIgnoreCase);

    /// Saved bundles open in the bundle builder; your Sub's own trigger words use the plain command editor.
    private void DrawOwnerBundles(bool canSend)
    {
        var aliases = plugin.Configuration.QuickCommands.Aliases;
        var rows = aliases.Select((cmd, i) => new ListDetailItem($"alias:{i}", cmd.Label, IsBundle(cmd) ? null : "服从者的指令", Group: ListGroups.Of(cmd))).ToList();
        if (ownerBundleList.Selected == NewBundleKey)
            rows.Add(new ListDetailItem(NewBundleKey, "新建组合", Group: ListGroups.WrittenByYou));
        var items = ListGroups.Finish(rows);
        QuickCommand? Find(string? key) => key is not null && key.StartsWith("alias:") && int.TryParse(key[6..], out var i) && i < aliases.Count ? aliases[i] : null;

        ownerBundleList.Draw("ownerBundles", items,
            () =>
            {
                if (!ImGui.Button("+ 新建##ownerBundle"))
                    return;
                CancelQuickCommandEdit();
                ClearOwnerBundleDraft();
                ownerBundleList.Select(NewBundleKey);
            },
            item =>
            {
                if (item is null)
                {
                    IconGlyph.WrappedDisabled("选择组合或点击「+ 新建」。");
                    return;
                }
                if (item.Key == NewBundleKey)
                {
                    var before = aliases.Count;
                    using (Section.Begin("ctqBuilder", "创建组合"))
                        DrawCustomTriggerQuickSection(canSend);
                    if (aliases.Count > before)
                        ownerBundleList.Select($"alias:{aliases.Count - 1}");
                    return;
                }
                if (Find(item.Key) is not { } cmd)
                    return;
                if (!IsBundle(cmd))
                {
                    DrawSavedQuickDetail(cmd, aliases, canSend, ownerBundleList, null);
                    return;
                }
                ImGui.PushID($"bundle_{cmd.Label}");
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Theme.AccentHover, cmd.Label);
                ContinueRowOrWrap(StarWidth);
                DrawFavoriteToggle(cmd, $"{cmd.Label}_{cmd.Command}");
                ContinueRowOrWrap(ButtonWidth("删除"));
                if (ConfirmDelete.Button("delete", cmd.Label))
                {
                    aliases.Remove(cmd);
                    ClearOwnerBundleDraft();
                    plugin.Configuration.Save();
                    ownerBundleList.Deleted();
                    ImGui.PopID();
                    return;
                }
                // The builder's Save ends the edit; reopen it so the detail pane always shows it.
                if (!ReferenceEquals(editingOwnerBundle, cmd))
                    BeginOwnerBundleEdit(cmd);
                using (Section.Begin("ctqBuilder"))
                    DrawCustomTriggerQuickSection(canSend);
                ImGui.PopID();
            },
            () => ownerBundleList.Selected == NewBundleKey ? ctqLabel.Trim().Length > 0 || ctqDraftActions.Count > 0
                : Find(ownerBundleList.Selected) is { } cmd && (IsBundle(cmd)
                    ? ReferenceEquals(editingOwnerBundle, cmd)
                      && (CustomTriggerCommand.BuildCastCommand(ctqLabel.Trim(), ctqDraftActions) != cmd.Command
                          || ctqLockSeconds != cmd.LockSeconds || ctqStruggle != cmd.Struggle || (ctqLockKey.Trim().Length > 0 ? ctqLockKey : null) != cmd.LockKey)
                    : QuickEditDirty(cmd)),
            item =>
            {
                CancelQuickCommandEdit();
                ClearOwnerBundleDraft();
                if (Find(item?.Key) is { } cmd)
                {
                    if (IsBundle(cmd))
                        BeginOwnerBundleEdit(cmd);
                    else
                        BeginQuickCommandEdit(cmd, aliases);
                }
            },
            "暂无保存的组合。服从者分享的组合和你新建的组合会显示在这里。");
    }
}
