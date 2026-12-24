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
    /// The new rules-only restraint being built: sent once as it is, or saved to the list.
    private RestraintDraft? adHocDraft;
    private LockSettings adHocLock;
    private string ownerRestraintSearch = "";

    /// The selected saved restraint's settings until Save. Its lock, key and struggle are send options and save at once.
    private RestraintDraft? ownerRestraintDraft;

    private const string SaveFirstReason = "请先保存或放弃更改。";

    private void DrawRestraintQuickSection(bool canSend)
    {
        DrawRestraintQuickSectionBody(canSend);
    }

    private readonly ListDetail ownerRestraintList = new();
    private bool creatingOwnerAdHoc;
    private const string NewAdHocKey = "new:adhoc";

    private void DrawRestraintQuickSectionBody(bool canSend)
    {
        var quick = plugin.Configuration.QuickCommands.Restraints;

        using (Section.Begin("restraintQuickCommands", "命令"))
        {
            DrawFixedQuickRow("解除束缚", "restraint unlock", canSend, FixedActionIds.RestraintUnlock);
            IconGlyph.HelpMarker("解除服从者身上的所有束缚。");
        }

        using (Section.Begin("restraintQuickConfigured", "你的束缚"))
        {
            ownerRestraintList.Draw("ownerRestraints", BuildOwnerRestraintItems(quick), () => DrawOwnerRestraintToolbar(quick),
                item => DrawOwnerRestraintDetail(item, quick, canSend), () => OwnerRestraintDirty(quick), item => OnOwnerRestraintSelected(item, quick),
                "暂无束缚。点击「+ 新建」添加服从者的束缚模组或纯规则束缚。");
        }

        DrawDrawnRestraintsSection(plugin.Configuration);
    }

    private List<ListDetailItem> BuildOwnerRestraintItems(List<QuickCommand> quick)
    {
        var sent = plugin.OwnerStatusEstimates.ForActivePairing?.Restraints;
        // A pick-at-send restraint's pieces are sent as "<label>: <piece>".
        string? Marker(string label) => sent?.FirstOrDefault(r => string.Equals(r.Reference, label, StringComparison.OrdinalIgnoreCase)
                || r.Reference?.StartsWith(label + ": ", StringComparison.OrdinalIgnoreCase) == true) is { } r
            ? r.ExpiresAtUtc is { } until ? $"已发送，{TimeText.Left(until)}" : "已发送"
            : null;

        var items = new List<ListDetailItem>();
        foreach (var cmd in quick.Where(x => x.RestraintCatalogId is not null))
        {
            var picture = cmd.ImageFile ?? cmd.SharedImageFile;
            items.Add(new ListDetailItem($"mod:{cmd.Label}", cmd.Label, "mod", Marker(cmd.Label), picture, picture is null ? FontAwesomeIcon.Image : null,
                ListGroups.Of(cmd)));
        }
        // The Sub's rules-only restraints arrive as self-contained `restraint wear` commands.
        foreach (var cmd in quick.Where(x => x.RestraintCatalogId is null))
            items.Add(new ListDetailItem($"shared:{cmd.Label}", cmd.Label, "rules-only", Marker(cmd.Label), null, FontAwesomeIcon.Handcuffs, ListGroups.Of(cmd)));
        if (creatingOwnerAdHoc)
            items.Add(new ListDetailItem(NewAdHocKey, "新建纯规则束缚", "rules-only", null, null, FontAwesomeIcon.Handcuffs, ListGroups.WrittenByYou));
        return ListGroups.Finish(items);
    }

    private void DrawOwnerRestraintToolbar(List<QuickCommand> quick)
    {
        if (ImGui.Button("+ 新建##ownerRestraint"))
        {
            ownerRestraintSearch = "";
            ImGui.OpenPopup("newOwnerRestraint");
        }
        if (!ImGui.BeginPopup("newOwnerRestraint"))
            return;

        if (ImGui.Selectable("纯规则束缚（无装备）"))
        {
            ResetAdHocDraft();
            creatingOwnerAdHoc = true;
            ownerRestraintList.Select(NewAdHocKey);
        }
        ImGui.Separator();
        ImGui.TextDisabled("或选择服从者的束缚模组：");
        ImGui.SetNextItemWidth(Scaled(260));
        ImGui.InputTextWithHint("##ownerRestraintSearch", "搜索束缚模组…", ref ownerRestraintSearch, 128);
        var catalog = plugin.Configuration.PeerRestraintCatalog.Values;
        using (ImRaii.Child("restraintModBrowser", new Vector2(Scaled(260), Scaled(200)), true))
        {
            var mods = catalog.Where(x => string.IsNullOrWhiteSpace(ownerRestraintSearch) || x.ModName.Contains(ownerRestraintSearch.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.ModName).ToList();
            if (mods.Count == 0)
                IconGlyph.WrappedDisabled(catalog.Count == 0 ? "服从者尚未分享束缚模组。" : "没有匹配项。");
            foreach (var entry in mods)
            {
                if (!ImGui.Selectable($"{entry.ModName}##restraintMod_{entry.Id}"))
                    continue;
                // Rows are keyed by Label, so a repeated mod gets a distinct one.
                var count = quick.Count(x => x.RestraintCatalogId == entry.Id);
                var label = count == 0 ? entry.ModName : $"{entry.ModName} ({count + 1})";
                quick.Add(new QuickCommand
                {
                    Label = label,
                    Command = "",
                    Source = ImportSource.Manual,
                    Target = entry.Id,
                    RestraintCatalogId = entry.Id,
                });
                plugin.Configuration.Save();
                creatingOwnerAdHoc = false;
                ownerRestraintDraft = RestraintDraft.Load(this, $"mod:{label}", quick[^1]);
                ownerRestraintList.Select($"mod:{label}");
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.EndPopup();
    }

    private static QuickCommand? FindOwnerRestraint(List<QuickCommand> quick, string? key) =>
        key is null ? null
        : key.StartsWith("mod:") ? quick.FirstOrDefault(x => x.RestraintCatalogId is not null && $"mod:{x.Label}" == key)
        : key.StartsWith("shared:") ? quick.FirstOrDefault(x => x.RestraintCatalogId is null && $"shared:{x.Label}" == key)
        : null;

    /// The Owner edits their own restraints; the Sub's shared rules-only ones are sent as they came.
    private static bool OwnerEditable(QuickCommand cmd) => cmd.RestraintCatalogId is not null || cmd.Source != ImportSource.Imported;

    private void OnOwnerRestraintSelected(ListDetailItem? item, List<QuickCommand> quick)
    {
        if (item?.Key == NewAdHocKey)
            return;
        creatingOwnerAdHoc = false;
        ownerRestraintDraft = FindOwnerRestraint(quick, item?.Key) is { } cmd && OwnerEditable(cmd) ? RestraintDraft.Load(this, item!.Key, cmd) : null;
    }

    private RestraintDraft OwnerDraftFor(string key, QuickCommand cmd)
    {
        if (ownerRestraintDraft?.Key != key)
            ownerRestraintDraft = RestraintDraft.Load(this, key, cmd);
        return ownerRestraintDraft;
    }

    private bool OwnerRestraintDirty(List<QuickCommand> quick)
    {
        var key = ownerRestraintList.Selected;
        if (key == NewAdHocKey)
            return adHocDraft is { } draft && (draft.Name.Trim().Length > 0 || HasAnyRule(draft.Rules));
        return ownerRestraintDraft is { } d && d.Key == key && FindOwnerRestraint(quick, key) is { } cmd && d.IsDirty(cmd);
    }

    private void ResetAdHocDraft()
    {
        adHocDraft = new RestraintDraft(this, NewAdHocKey, rulesOnly: true);
        adHocLock = new LockSettings(null);
    }

    private void DrawOwnerRestraintDetail(ListDetailItem? item, List<QuickCommand> quick, bool canSend)
    {
        if (item is null)
        {
            IconGlyph.WrappedDisabled("选择束缚或点击「+ 新建」。");
            return;
        }
        if (item.Key == NewAdHocKey)
        {
            var cancelled = false;
            DrawDetailHeader("新建纯规则束缚", "发送一次或保存到你的束缚列表", null, FontAwesomeIcon.Handcuffs, null, () =>
            {
                if (ImGui.Button("取消##adHocRestraint"))
                    cancelled = true;
            });
            if (cancelled)
            {
                creatingOwnerAdHoc = false;
                ownerRestraintList.Deleted();
                return;
            }
            DrawAdHocRestraintSection(quick);
            return;
        }
        if (FindOwnerRestraint(quick, item.Key) is not { } cmd)
            return;
        if (cmd.RestraintCatalogId is null && !OwnerEditable(cmd))
        {
            DrawDetailHeader(cmd.Label, "服从者的纯规则束缚", null, FontAwesomeIcon.Handcuffs, null, () => { });
            DrawSavedQuickRow(cmd, quick, canSend, listDetail: ownerRestraintList);
            if (cmd.RestraintRules is { Count: > 0 })
                DrawOwnerRedraw(cmd);
            return;
        }
        DrawOwnerRestraintEditor(item.Key, cmd, quick);
    }

    /// A mod restraint, or a rules-only one the Owner saved: one draft, saved or discarded together.
    private void DrawOwnerRestraintEditor(string key, QuickCommand cmd, List<QuickCommand> list)
    {
        var draft = OwnerDraftFor(key, cmd);
        var mod = cmd.RestraintCatalogId is not null;
        ImGui.PushID($"restraintQuick_{key}");
        var hasRules = cmd.RestraintRules is { Count: > 0 };
        var pickAtSend = RestraintPieces.IsPickAtSend(cmd);
        var hasEquipment = !mod || pickAtSend || cmd.RestraintItemId > 0 && GlamourerIpc.GetItemSlot((uint)cmd.RestraintItemId.Value) is not null;
        var catalogAvailable = cmd.RestraintCatalogId is not { } availableCatalogId ||
            plugin.Configuration.PeerRestraintCatalog.ContainsKey(availableCatalogId) ||
            (plugin.Configuration.Role == PluginRole.Sub && plugin.Configuration.RestraintMapping.LocalCatalog.ContainsKey(availableCatalogId));
        var dirty = draft.IsDirty(cmd);

        var deleted = false;
        var kind = !mod ? "你的纯规则束缚"
            : cmd.ImageFile is null && cmd.SharedImageFile is not null ? "模组束缚 · 服从者的图片" : "模组束缚";
        DrawDetailHeader(cmd.Label, kind, mod ? cmd.ImageFile ?? cmd.SharedImageFile : null, mod ? FontAwesomeIcon.Image : FontAwesomeIcon.Handcuffs,
            !mod ? null : () => ImageTile.DrawPicker("restraintQuickPicture", cmd.ImageFile, plugin.FileDialogManager, plugin.Snapshot, file =>
            {
                cmd.ImageFile = file;
                plugin.Configuration.Save();
            }),
            () =>
            {
                DrawFavoriteToggle(cmd, cmd.Label);
                ImGui.SameLine();
                // "Delete", not "Remove": on the Owner's side "Remove" reads as "take this restraint off my Sub".
                if (ConfirmDelete.Button("delete", cmd.Label))
                {
                    ImageTile.Delete(cmd.ImageFile);
                    list.Remove(cmd);
                    ImageTile.DeleteUnusedShared(plugin.Configuration.QuickCommands.AllRows(l => l.Restraints).Select(c => c.SharedImageFile));
                    plugin.Configuration.Save();
                    deleted = true;
                }
            });
        if (deleted)
        {
            ownerRestraintList.Deleted();
            ImGui.PopID();
            return;
        }
        if (mod && cmd.SubHasPicture && cmd.SharedImageFile is null && cmd.ImageFile is null)
            IconGlyph.WrappedDisabled("服从者已为此束缚设置图片，但未与你分享。");
        else if (mod && cmd.ImageFile is null && cmd.SharedPictureRef is not null && !ImageTile.SharedExists(cmd.SharedImageFile))
            IconGlyph.WrappedDisabled("尚未下载服从者的束缚图片。点击同步页的「获取最新内容」重试。");

        Section.SubHeading("发送");
        var piece = pickAtSend ? RestraintPieces.DrawCombo(plugin.Configuration, $"restraintQuick_{cmd.Label}", cmd, Scaled(220)) : null;
        if (pickAtSend)
            ImGui.SameLine();
        var toSend = piece ?? cmd;
        if (SendButton.Draw(plugin, new SendSpec($"enable_{cmd.Label}", mod ? "启用并锁定" : "发送")
        {
            Command = OwnerMoodleOverride.ForSend(plugin.Configuration, toSend),
            BlockedReason = dirty ? SaveFirstReason
                : !hasRules ? "请先设置并保存规则。"
                : !hasEquipment ? "选择此模组应装备的 Glamourer 物品并保存。"
                : !catalogAvailable ? "服从者的共享目录中已没有此束缚模组。"
                : pickAtSend && piece is null ? "请选择要发送的部件。"
                : null,
        }) && piece is not null)
            RestraintPieces.Sent(plugin.Configuration, cmd, piece);
        OwnerLockOption.DrawStacked($"restraintQuick_{cmd.Label}", cmd, plugin.Configuration);
        if (!hasRules)
            Status.Line(StatusKind.Caution, "尚无规则，请先在下方设置并保存后再启用。");
        if (!hasEquipment)
            Status.Line(StatusKind.Caution, "选择此模组应装备并锁定的 Glamourer 物品。");
        if (!catalogAvailable)
            Status.Line(StatusKind.Caution, "最新共享目录中已没有此束缚模组。请在服从者重新分享后再次选择。");

        Section.SubHeading(mod ? "名称与物品" : "名称");
        ItemWidth(220);
        ImGui.InputText("名称##restraintQuickLabel", ref draft.Name, 80);
        IconGlyph.HelpMarker(mod
            ? "此名称供你区分同一模组的不同条目。"
            : "此名称仅供自己辨认，不用于匹配服从者的设置。");
        if (mod)
        {
            var catalogEntry = plugin.Configuration.PeerRestraintCatalog.GetValueOrDefault(cmd.RestraintCatalogId ?? "");
            ImGui.Checkbox("发送时选择##restraintQuickPickAtSend", ref draft.PickAtSend);
            IconGlyph.HelpMarker("整个模组共用一个束缚，在发送按钮旁选择具体部件。适用于含多个部件的模组包，例如口塞包。所选部件将使用相同的规则、状态和锁。");
            if (!draft.PickAtSend)
            {
                TextWithActions($"Glamourer 物品：{(draft.ItemId is { } equippedItem ? PieceLabel(equippedItem, catalogEntry?.ItemNames) : "（未选择）")}", ButtonWidth("选择物品…"));
                if (ImGui.Button("选择物品…##restraintQuick"))
                    plugin.ItemPickerWindow.OpenForItemIds(draft.Name, catalogEntry?.ChangedItemIds.ToHashSet() ?? [], (chosenId, _) => draft.ItemId = chosenId, catalogEntry?.ItemNames);
            }
            else if (catalogEntry is not null)
                IconGlyph.WrappedDisabled($"此模组已分享 {RestraintPieces.Of(plugin.Configuration, cmd).Count} 个部件。");
        }

        Section.SubHeading("限制");
        DrawRestraintRuleCheckboxes(draft.Rules, $"restraintQuickRule_{key}", forOwner: true, rulesOnly: !mod);

        Section.SubHeading("附加状态");
        OwnerMoodleOverride.Draw($"restraintQuick_{key}", plugin.Configuration, ref draft.MoodleOverride);
        ImGui.Checkbox("应用时重绘##ownerRedrawDraft", ref draft.Redraw);
        IconGlyph.HelpMarker(OwnerRedrawHelp);

        var name = draft.Name.Trim();
        var draftEquipment = !mod || draft.PickAtSend || draft.ItemId > 0 && GlamourerIpc.GetItemSlot((uint)draft.ItemId.Value) is not null;
        var invalid = name.Length == 0 ? "请填写名称。"
            : list.Any(x => x != cmd && string.Equals(x.Label, name, StringComparison.OrdinalIgnoreCase)) ? "已有同名束缚。"
            : !HasAnyRule(draft.Rules) ? "请至少选择一条规则。"
            : !BoundAnimationsConfigured(draft.Rules, rulesOnly: !mod) ? "保存前请为已勾选的手铐、脚镣或全身束缚规则逐一选择动画。"
            : !draftEquipment ? "选择此模组应装备并锁定的 Glamourer 物品。"
            : null;
        DrawSaveBar(key, dirty, invalid,
            () =>
            {
                draft.Apply(cmd);
                plugin.Configuration.Save();
                // The list is keyed by name, so a rename moves the selection with it in the same frame.
                var newKey = $"{(mod ? "mod" : "shared")}:{cmd.Label}";
                ownerRestraintDraft = RestraintDraft.Load(this, newKey, cmd);
                ownerRestraintList.Select(newKey);
            },
            () => ownerRestraintDraft = RestraintDraft.Load(this, key, cmd));

        ImGui.PopID();
    }

    /// Built with its full definition in the command, so it can be sent once or saved to the list.
    private void DrawAdHocRestraintSection(List<QuickCommand> quick)
    {
        if (adHocDraft is null)
            ResetAdHocDraft();
        var draft = adHocDraft!;
        IconGlyph.WrappedDisabled("只发送强制姿势、仅限步行、口塞或禁用技能等规则，不含装备。");

        ItemWidth(220);
        ImGui.InputText("名称##adHocRestraint", ref draft.Name, 32);
        IconGlyph.HelpMarker("此名称仅供自己辨认，不用于匹配服从者的设置。");
        OwnerMoodleOverride.Draw("adHocRestraint", plugin.Configuration, ref draft.MoodleOverride);
        ImGui.Checkbox("应用时重绘##adHocRedraw", ref draft.Redraw);
        IconGlyph.HelpMarker(OwnerRedrawHelp);

        Section.SubHeading("限制");
        DrawRestraintRuleCheckboxes(draft.Rules, "adHocRestraint", forOwner: true, rulesOnly: true);

        var name = draft.Name.Trim();
        var hasAnyRule = HasAnyRule(draft.Rules);
        var boundAnimationsConfigured = BoundAnimationsConfigured(draft.Rules, rulesOnly: true);
        if (hasAnyRule && !boundAnimationsConfigured)
            Status.Line(StatusKind.Caution, "选中的动画缺失或已失效，请重新选择或清除。");
        var unfinished = name.Length == 0 || !hasAnyRule || !boundAnimationsConfigured
            ? "发送前请设置标签并至少选择一条规则。"
            : null;

        Section.SubHeading("发送一次");
        var command = unfinished is null ? RestraintCommand.BuildWearCommand(null, null, name, draft.BuildRules(), draft.Redraw) : "";
        SendButton.Draw(plugin, new SendSpec("adHocRestraint", "发送")
        {
            Command = unfinished is null
                ? OwnerLockOption.Apply(OwnerMoodleOverride.Apply(
                    RestraintStruggle.Insert(command, new StruggleSetting(adHocLock.Struggle, adHocLock.Seconds is null ? 0 : adHocLock.PenaltyMinutes)),
                    draft.MoodleOverride), adHocLock.Seconds, adHocLock.Key)
                : null,
            BlockedReason = unfinished,
            Help = "按当前设置发送，不添加到列表。",
            AnchorQuickSend = true,
        });
        OwnerLockOption.Draw("adHocRestraint", ref adHocLock, LockKind.Restraint, LockLayout.Stacked);

        var taken = quick.Any(x => string.Equals(x.Label, name, StringComparison.OrdinalIgnoreCase));
        DrawSaveBar(NewAdHocKey, name.Length > 0 || hasAnyRule, unfinished ?? (taken ? "已有同名束缚，请更换标签后保存。" : null),
            () => SaveAdHocRestraint(quick, command),
            ResetAdHocDraft, "保存到我的束缚");
    }

    /// An Owner-made entry: catalog sync only replaces entries it imported, so this one stays.
    private void SaveAdHocRestraint(List<QuickCommand> quick, string command)
    {
        var draft = adHocDraft!;
        var label = draft.Name.Trim();
        quick.Add(new QuickCommand
        {
            Label = label,
            Command = command,
            Source = ImportSource.Manual,
            RestraintRules = draft.BuildRules(),
            RestraintRedraw = draft.Redraw,
            MoodleOverride = draft.MoodleOverride,
            LockSeconds = adHocLock.Seconds,
            LockKey = string.IsNullOrEmpty(adHocLock.Key) ? null : adHocLock.Key,
            Struggle = adHocLock.Struggle,
            StrugglePenaltyMinutes = adHocLock.Seconds is null ? 0 : adHocLock.PenaltyMinutes,
        });
        plugin.Configuration.Save();
        creatingOwnerAdHoc = false;
        ResetAdHocDraft();
        ownerRestraintDraft = RestraintDraft.Load(this, $"shared:{label}", quick[^1]);
        ownerRestraintList.Select($"shared:{label}");
    }
}
