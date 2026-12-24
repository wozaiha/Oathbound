using System;
using System.Collections.Generic;
using System.Linq;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Glamourer.Api.Enums;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

public sealed partial class ModuleWindow
{
    private const string NewCollarKey = "new";

    private readonly ListDetail collarList = new();
    private CollarPreset? collarDraft;
    private string? collarDraftKey;

    private void DrawCollarModule()
    {
        var config = plugin.Configuration;
        IconGlyph.WrappedDisabled("可为每位主人分别制作项圈，也可共用。主人可锁上获准使用的项圈，接受配对时会戴上对应的默认项圈。");

        if (plugin.RuntimeState.CollarForceLocked && plugin.CollarCommand.CurrentPreset is { } locked)
            Status.Line(StatusKind.Info, $"已锁上「{locked.Name}」。仅对应主人发送「collar unlock」或解除该配对才能解锁。安全词不会移除项圈。");

        using (Section.Begin("collarPresets", "项圈"))
            DrawCollarPresetList(config);
        using (Section.Begin("collarDefaults", "各主人的默认项圈"))
            DrawCollarDefaults(config);
    }

    private static string CollarKey(CollarPreset preset) => $"collar:{preset.Id}";

    private List<SubOwnerPairing> SubSidePairings() =>
        plugin.Configuration.Pairings.Where(p => p is { Direction: PairingDirection.SubSide, IsPaired: true })
            .Select(p => new SubOwnerPairing(p.Id, p.PeerName ?? "主人")).ToList();

    private readonly record struct SubOwnerPairing(Guid Id, string Name);

    private void DrawCollarPresetList(PluginConfig config)
    {
        var items = config.Collars.Presets.Select(p => new ListDetailItem(CollarKey(p), p.Name,
            Badge: AccessBadge(p),
            Marker: plugin.CollarCommand.IsLockedPreset(p.Id) ? "已锁定" : null,
            Icon: FontAwesomeIcon.Lock)).ToList();
        if (collarDraftKey == NewCollarKey)
            items.Add(new ListDetailItem(NewCollarKey, collarDraft?.Name is { Length: > 0 } n ? n : "新建项圈", Icon: FontAwesomeIcon.Plus));

        collarList.Draw("collarList", items,
            () =>
            {
                if (ImGui.Button("+ 新建##collarPreset"))
                {
                    collarDraft = new CollarPreset();
                    collarDraftKey = NewCollarKey;
                    collarList.Select(NewCollarKey);
                }
            },
            item => DrawCollarDetail(config, item),
            () => collarDraftKey is { } key && CollarDraftDirty(config, key),
            item => LoadCollarDraft(config, item?.Key),
            "暂无项圈，点击「+ 新建」添加。");
    }

    private string? AccessBadge(CollarPreset preset)
    {
        if (preset.AllOwners)
            return null;
        var names = SubSidePairings().Where(p => preset.PairingIds.Contains(p.Id)).Select(p => p.Name).ToList();
        return names.Count == 0 ? "无主人" : string.Join(", ", names);
    }

    private void LoadCollarDraft(PluginConfig config, string? key)
    {
        collarDraftKey = key;
        collarDraft = key is null ? null
            : key == NewCollarKey ? new CollarPreset()
            : config.Collars.Presets.FirstOrDefault(p => CollarKey(p) == key)?.Clone();
    }

    private CollarPreset? SavedCollar(PluginConfig config, string key) => config.Collars.Presets.FirstOrDefault(p => CollarKey(p) == key);

    private bool CollarDraftDirty(PluginConfig config, string key)
    {
        if (collarDraft is null)
            return false;
        if (key == NewCollarKey)
            return collarDraft.Name.Trim().Length > 0 || collarDraft.IsConfigured;
        return SavedCollar(config, key) is { } saved && !SameCollar(saved, collarDraft);
    }

    private static bool SameCollar(CollarPreset a, CollarPreset b) =>
        a.Name.Trim() == b.Name.Trim() && a.ItemId == b.ItemId && a.Stain == b.Stain && a.Stain2 == b.Stain2
        && a.RingItemId == b.RingItemId && a.RingStain == b.RingStain && a.RingStain2 == b.RingStain2
        && a.MoodleStatusId == b.MoodleStatusId && SameAccess(a, b);

    private static bool SameAccess(CollarPreset a, CollarPreset b) =>
        a.AllOwners == b.AllOwners && (a.AllOwners || a.PairingIds.ToHashSet().SetEquals(b.PairingIds));

    private void DrawCollarDetail(PluginConfig config, ListDetailItem? item)
    {
        if (item is null)
        {
            IconGlyph.WrappedDisabled("选择一个项圈，或点击「+ 新建」。");
            return;
        }
        // + New changes the selection mid-frame; drawing the old item now would load it over the new draft.
        if (item.Key != collarList.Selected)
            return;
        if (collarDraftKey != item.Key || collarDraft is null)
            LoadCollarDraft(config, item.Key);
        if (collarDraft is not { } draft)
            return;

        var saved = item.Key == NewCollarKey ? null : SavedCollar(config, item.Key);
        var locked = saved is not null && plugin.CollarCommand.IsLockedPreset(saved.Id);
        var key = item.Key;

        ImGui.TextColored(Theme.AccentHover, saved?.Name ?? "新建项圈");
        if (saved is not null && !locked && ConfirmDelete.Button($"delete_{key}", saved.Name))
        {
            plugin.CollarCommand.DeletePreset(saved.Id);
            collarDraft = null;
            collarDraftKey = null;
            collarList.Deleted();
            return;
        }
        if (locked)
            Status.Line(StatusKind.Info, "已锁定在你身上。解锁前无法更改部件和状态效果，仍可更改使用者。");

        using (ImRaii.Disabled(locked))
        {
            Section.SubHeading("名称");
            ItemWidth(220);
            var name = draft.Name;
            if (ImGui.InputText($"##collarName{key}", ref name, 60))
                draft.Name = name;
            IconGlyph.HelpMarker("主人选择项圈时看到的名称，例如主人的名字。");
            if (draft.Name.Trim().Length > 0 && config.Collars.NameTaken(draft.Name, saved?.Id))
                Status.Line(StatusKind.Caution, "已有同名项圈。");

            Section.SubHeading("颈部装备");
            DrawCollarPiece(key + "neck", ApiEquipSlot.Neck, "可选任意颈部装备，无需实际持有。",
                draft.ItemId, id => { draft.ItemId = id; if (id is null) draft.Stain = draft.Stain2 = 0; }, () => (draft.Stain, draft.Stain2), (a, b) => (draft.Stain, draft.Stain2) = (a, b));

            Section.SubHeading("环");
            DrawCollarPiece(key + "ring", ApiEquipSlot.LFinger, "可选一枚随项圈一起锁定的戒指，无需实际持有。",
                draft.RingItemId, id => { draft.RingItemId = id; if (id is null) draft.RingStain = draft.RingStain2 = 0; }, () => (draft.RingStain, draft.RingStain2), (a, b) => (draft.RingStain, draft.RingStain2) = (a, b));

            Section.SubHeading("状态效果");
            var current = Guid.TryParse(draft.MoodleStatusId, out var statusId) ? new AttachedMoodleRef { StatusId = statusId, StatusName = draft.MoodleStatusName ?? "" } : null;
            if (DrawAttachedMoodlePicker($"collarMoodle{key}", current, config, out var picked))
            {
                draft.MoodleStatusId = picked?.StatusId.ToString();
                draft.MoodleStatusName = picked?.StatusName;
            }
            IconGlyph.HelpMarker(config.UseBuiltinMoodles
                ? "可选，锁定时显示此状态，否则显示 Oathbound 内置项圈状态。使用安全词后仍保留。"
                : "可选，锁定时显示此状态。使用安全词后仍保留。");
        }

        Section.SubHeading("允许使用的主人");
        DrawCollarAccess(key, draft, locked ? config.CollarOwningPairingId : null);

        var invalid = draft.Name.Trim().Length == 0 ? "请填写名称。"
            : config.Collars.NameTaken(draft.Name, saved?.Id) ? "已有同名项圈。"
            : !draft.IsConfigured ? "请选择颈部装备或戒指。"
            : null;
        var dirty = CollarDraftDirty(config, key);
        DrawSaveBar(key, dirty, invalid,
            () =>
            {
                if (locked && saved is not null)
                {
                    plugin.CollarCommand.SetAccess(saved.Id, draft.AllOwners, draft.PairingIds);
                    LoadCollarDraft(config, key);
                    return;
                }
                var toSave = draft.Clone();
                if (!plugin.CollarCommand.SavePreset(toSave))
                    return;
                var savedKey = CollarKey(toSave);
                collarList.Select(savedKey);
                LoadCollarDraft(config, savedKey);
            },
            () =>
            {
                if (key == NewCollarKey)
                {
                    collarDraft = null;
                    collarDraftKey = null;
                    collarList.Deleted();
                }
                else
                    LoadCollarDraft(config, key);
            });
    }

    private void DrawCollarPiece(string id, ApiEquipSlot slot, string help, ulong? itemId, Action<ulong?> setItem,
        Func<(byte, byte)> getStains, Action<byte, byte> setStains)
    {
        var label = itemId is { } chosen ? GetItemName(chosen) : "（未选择）";
        TextWithActions($"物品：{label}", ButtonWidth("选择物品…") + (itemId is null ? 0 : ButtonWidth("清除") + ImGui.GetStyle().ItemSpacing.X));
        if (ImGui.Button($"选择物品…##{id}"))
            plugin.ItemPickerWindow.Open(slot, (chosenId, _) => setItem(chosenId));
        if (itemId is not null)
        {
            ImGui.SameLine();
            if (ImGui.Button($"清除##{id}"))
                setItem(null);
        }
        IconGlyph.HelpMarker(help);
        if (itemId is null)
            return;
        var (stain, stain2) = getStains();
        var changed = DyePicker.Draw($"染色 1##{id}", ref stain, Scaled(170));
        changed |= DyePicker.Draw($"染色 2##{id}", ref stain2, Scaled(170));
        if (changed)
            setStains(stain, stain2);
    }

    /// `owner` is the pairing that locked this collar; it can't be taken off the list while locked.
    private void DrawCollarAccess(string key, CollarPreset draft, Guid? owner)
    {
        var all = draft.AllOwners;
        if (ImGui.RadioButton($"所有主人##{key}", all))
            draft.AllOwners = true;
        ImGui.SameLine();
        if (ImGui.RadioButton($"仅以下主人##{key}", !all))
        {
            draft.AllOwners = false;
            if (owner is { } lockedBy && !draft.PairingIds.Contains(lockedBy))
                draft.PairingIds.Add(lockedBy);
        }
        if (draft.AllOwners)
            return;

        var pairings = SubSidePairings();
        if (pairings.Count == 0)
            IconGlyph.WrappedDisabled("你还没有主人。");
        foreach (var pairing in pairings)
        {
            var on = draft.PairingIds.Contains(pairing.Id);
            using (ImRaii.Disabled(pairing.Id == owner))
            {
                if (ImGui.Checkbox($"{pairing.Name}##{key}{pairing.Id}", ref on))
                {
                    if (on) draft.PairingIds.Add(pairing.Id);
                    else draft.PairingIds.Remove(pairing.Id);
                }
            }
            if (pairing.Id == owner && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("该主人为你锁上了此项圈。");
        }
        if (draft.PairingIds.Count == 0)
            Status.Line(StatusKind.Caution, "没有主人可以使用此项圈。");
    }

    private void DrawCollarDefaults(PluginConfig config)
    {
        var pairings = config.Pairings.Where(p => p is { Direction: PairingDirection.SubSide, IsPaired: true }).ToList();
        if (pairings.Count == 0)
        {
            IconGlyph.WrappedDisabled("有主人后，可在这里选择配对或执行「collar lock」时戴上的项圈。");
            return;
        }
        foreach (var pairing in pairings)
        {
            var usable = config.Collars.UsableBy(pairing.Id).ToList();
            var current = plugin.CollarCommand.DefaultFor(pairing.Id);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(pairing.PeerName ?? "主人");
            ImGui.SameLine(Scaled(160));
            ItemWidth(220);
            using (ImRaii.Disabled(usable.Count == 0))
            {
                if (ImGui.BeginCombo($"##collarDefault{pairing.Id}", current?.Name ?? "（没有可用的项圈）"))
                {
                    foreach (var preset in usable)
                        if (ImGui.Selectable($"{preset.Name}##{preset.Id}", preset.Id == current?.Id))
                            plugin.CollarCommand.SetDefault(pairing, preset.Id);
                    ImGui.EndCombo();
                }
            }
        }
    }

    /// The collar applies at pairing acceptance or via `collar lock`; picking a collar only appears once the Sub's
    /// catalog offers collars.
    private void DrawCollarQuickSection(bool canSend)
    {
        var pairing = plugin.Configuration.GetActivePairing() is { Direction: PairingDirection.OwnerSide } p ? p : null;
        using (Section.Begin("collarQuick"))
        {
            if (pairing?.PeerCollars is { } collars)
            {
                if (!CollarPicker.Draw(plugin, pairing, "collarModule", Scaled(220)))
                    Status.Line(StatusKind.Caution, collars.Count == 0 ? "服从者尚未制作你有权使用的项圈。" : "选择项圈。");
                ImGui.SameLine();
            }
            DrawCommandButtons(canSend,
                new RowCommand("锁上项圈", pairing is null ? "collar lock" : CollarPicker.LockCommand(pairing), FixedActionIds.CollarLock, "为服从者戴上选中的项圈并锁定。"),
                new RowCommand("解锁项圈", "collar unlock", FixedActionIds.CollarUnlock, "解锁服从者的项圈，仍保持佩戴。"));
        }
    }
}
