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
    private string subRestraintSearch = "";

    /// The selected restraint's settings until Save.
    private RestraintDraft? subRestraintDraft;
    private StatusMessage? restraintActionResult;

    private readonly Dictionary<string, string> restraintKeyGuesses = new();

    /// One Struggle button per lock that allows it. Also drawn in the main window's header.
    public void DrawStruggleRow(string id)
    {
        var any = false;
        foreach (var worn in plugin.RestraintCommand.Worn.ToList())
        {
            if (RestraintCommand.StruggleAvailable(worn) is not { } setting)
                continue;
            any = true;
            ImGui.PushID($"struggle{id}_{worn.RuntimeId}");
            DrawStruggleButton(worn, setting);
            ImGui.PopID();
        }
        if (!any && plugin.RestraintCommand.Worn.Count == 0)
            restraintActionResult = null;
        if (any)
            Status.Line(restraintActionResult);
    }

    private void DrawStruggleButton(WornRestraint worn, StruggleSetting setting)
    {
        var wait = RestraintCommand.StruggleWait(worn);
        var caged = plugin.CageService.IsCaged;
        using (ImRaii.Disabled(wait is not null || caged))
        {
            if (ImGui.Button(wait is { } w ? $"挣扎：{worn.Reference}（{TimeText.Until(w)} 可重试）" : $"挣扎：{worn.Reference}"))
                restraintActionResult = ResultMessage(plugin.RestraintCommand.Struggle(worn.RuntimeId));
        }
        IconGlyph.HelpMarker(caged
            ? $"在笼中无法挣扎。开笼后可{RestraintStruggle.Describe(setting)}。"
            : $"主人允许你尝试挣脱：{RestraintStruggle.Describe(setting)}。成功后会移除束缚并通知主人。");
    }

    private static StatusMessage ResultMessage(LocalTestResult result) =>
        new(result.Success ? StatusKind.Ok : StatusKind.Error, result.Message);

    private void DrawRestraintKeyRow(WornRestraint worn)
    {
        var guess = restraintKeyGuesses.GetValueOrDefault(worn.RuntimeId, "");
        ItemWidth(140);
        if (ImGui.InputTextWithHint("##key", "钥匙…", ref guess, RestraintKey.MaxLength, ImGuiInputTextFlags.Password))
            restraintKeyGuesses[worn.RuntimeId] = guess;
        var wait = RestraintCommand.KeyWait(worn);
        var caged = plugin.CageService.IsCaged;
        ImGui.SameLine();
        using (ImRaii.Disabled(wait is not null || guess.Trim().Length == 0 || caged))
        {
            if (ImGui.Button(wait is { } w ? $"解锁（{TimeText.Until(w)} 可重试）" : "解锁"))
            {
                restraintActionResult = ResultMessage(plugin.RestraintCommand.TryKey(worn.RuntimeId, guess));
                restraintKeyGuesses.Remove(worn.RuntimeId);
            }
        }
        IconGlyph.HelpMarker(caged
            ? "在笼中无法使用钥匙。"
            : "如果主人给了你钥匙，在此输入即可解除束缚。主人会收到通知。");
    }

    private readonly ListDetail subRestraintList = new();
    private bool creatingRulesOnly;
    private const string NewRulesOnlyKey = "new:rulesonly";

    private void DrawRestraintsModule()
    {
        var config = plugin.Configuration;
        IconGlyph.WrappedDisabled("配置主人可以使用的束缚。别名可切换对应束缚，主人可通过「解除束缚」全部解除。");

        using (Section.Begin("configuredRestraintMods", "你的束缚"))
        {
            subRestraintList.Draw("subRestraints", BuildSubRestraintItems(config), DrawSubRestraintToolbar,
                item => DrawSubRestraintDetail(config, item), SubRestraintDirty, OnSubRestraintSelected,
                "暂无束缚。点击「+ 新建」添加。");
        }

        DrawGagSpeechSection(config);
        DrawDrawnRestraintsSection(config);
    }

    private string? gagSoundsBuffer;
    private const string GagPreviewText = "你好，可以放我走吗？";

    /// The Sub's own setting only: it never reaches the Owner, who just sees the gag level they sent.
    private void DrawGagSpeechSection(PluginConfig config)
    {
        using var box = Section.Begin("gagSpeech", "口塞语音");
        IconGlyph.WrappedDisabled("佩戴口塞时的聊天效果。");

        gagSoundsBuffer ??= string.Join(", ", config.GagSounds);
        ItemWidth(320);
        ImGui.InputTextWithHint("你的口塞拟声词##gagSounds", "mmph, nngh, hrrmf", ref gagSoundsBuffer, 400);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            config.GagSounds = ChatGagService.ParseGagSounds(gagSoundsBuffer);
            gagSoundsBuffer = string.Join(", ", config.GagSounds);
            config.Save();
        }
        IconGlyph.HelpMarker($"用英文逗号分隔，最多 {ChatGagService.MaxGagSounds} 个。约一半含混的单词会替换成这些声音，其余会模拟戴口塞发音。仅允许字母及 '、-、~。");

        foreach (var level in new[] { GagLevel.Medium, GagLevel.Heavy })
            IconGlyph.WrappedDisabled($"{level}: {ChatGagService.Garble(GagPreviewText, level, config.GagSounds, new Random(1))}");
    }

    private List<ListDetailItem> BuildSubRestraintItems(PluginConfig config)
    {
        string? Marker(string runtimeId) => plugin.RestraintCommand.Worn.FirstOrDefault(w => w.RuntimeId == runtimeId) is { } worn
            ? worn.Lock is null ? "已佩戴" : "已锁定"
            : null;

        var items = new List<ListDetailItem>();
        foreach (var mod in config.RestraintMapping.ConfiguredMods)
            items.Add(new ListDetailItem($"mod:{mod.Id}", mod.Name, "mod", Marker($"catalog:{mod.CatalogId}"), mod.ImageFile,
                mod.ImageFile is null ? FontAwesomeIcon.Image : null));
        foreach (var device in config.RestraintMapping.Devices.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            items.Add(new ListDetailItem($"dev:{device.Id}", device.Name, "rules-only", Marker(device.Id), null, FontAwesomeIcon.Handcuffs));
        if (creatingRulesOnly)
            items.Add(new ListDetailItem(NewRulesOnlyKey, "新建纯规则束缚", "rules-only", null, null, FontAwesomeIcon.Handcuffs));
        return items;
    }

    private void DrawSubRestraintToolbar()
    {
        if (ImGui.Button("+ 新建##subRestraint"))
        {
            subRestraintSearch = "";
            ImGui.OpenPopup("newSubRestraint");
        }
        if (!ImGui.BeginPopup("newSubRestraint"))
            return;

        if (ImGui.Selectable("纯规则束缚（无装备）"))
        {
            subRestraintDraft = new RestraintDraft(this, NewRulesOnlyKey, rulesOnly: true);
            creatingRulesOnly = true;
            subRestraintList.Select(NewRulesOnlyKey);
        }
        ImGui.Separator();
        ImGui.TextDisabled("或选择 Penumbra 中的束缚模组：");
        ImGui.SetNextItemWidth(Scaled(260));
        ImGui.InputTextWithHint("##subRestraintSearch", "搜索束缚模组…", ref subRestraintSearch, 128);
        var config = plugin.Configuration;
        var configured = config.RestraintMapping.ConfiguredMods;
        using (ImRaii.Child("subRestraintModBrowser", new Vector2(Scaled(260), Scaled(200)), true))
        {
            var mods = config.RestraintMapping.LocalCatalog.Values
                .Where(x => string.IsNullOrWhiteSpace(subRestraintSearch) || x.ModName.Contains(subRestraintSearch.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.ModName).ToList();
            if (mods.Count == 0)
                IconGlyph.WrappedDisabled(config.RestraintMapping.LocalCatalog.Count == 0 ? "未找到束缚模组，请在扫描设置中重新扫描。" : "没有匹配项。");
            foreach (var entry in mods)
            {
                if (!ImGui.Selectable($"{entry.ModName}##subRestraint_{entry.Id}"))
                    continue;
                // The same mod can be configured more than once, so each gets a distinct name.
                var count = configured.Count(x => x.CatalogId == entry.Id);
                var created = new ConfiguredModRestraint { CatalogId = entry.Id, Name = count == 0 ? entry.ModName : $"{entry.ModName} ({count + 1})" };
                configured.Add(created);
                config.Save();
                creatingRulesOnly = false;
                subRestraintDraft = RestraintDraft.Load(this, $"mod:{created.Id}", created);
                subRestraintList.Select($"mod:{created.Id}");
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.EndPopup();
    }

    private void OnSubRestraintSelected(ListDetailItem? item)
    {
        if (item?.Key == NewRulesOnlyKey)
            return;
        creatingRulesOnly = false;
        subRestraintDraft = item is null ? null : LoadSubDraft(item.Key);
    }

    private RestraintDraft? LoadSubDraft(string key)
    {
        var mapping = plugin.Configuration.RestraintMapping;
        if (key.StartsWith("mod:") && mapping.ConfiguredMods.FirstOrDefault(m => $"mod:{m.Id}" == key) is { } mod)
            return RestraintDraft.Load(this, key, mod);
        if (key.StartsWith("dev:") && mapping.Devices.TryGetValue(key[4..], out var device))
            return RestraintDraft.Load(this, key, device);
        return null;
    }

    /// The draft for `key`, loaded fresh when the selection moved without onSelected (e.g. the first auto-pick).
    private RestraintDraft? SubDraftFor(string key)
    {
        if (subRestraintDraft?.Key != key)
            subRestraintDraft = key == NewRulesOnlyKey ? new RestraintDraft(this, key, rulesOnly: true) : LoadSubDraft(key);
        return subRestraintDraft;
    }

    private bool SubRestraintDirty()
    {
        var mapping = plugin.Configuration.RestraintMapping;
        if (subRestraintList.Selected is not { } key || subRestraintDraft is not { } draft || draft.Key != key)
            return false;
        if (key == NewRulesOnlyKey)
            return draft.Alias.Trim().Length > 0 || HasAnyRule(draft.Rules);
        if (mapping.ConfiguredMods.FirstOrDefault(m => $"mod:{m.Id}" == key) is { } mod)
            return draft.IsDirty(mod);
        return key.StartsWith("dev:") && mapping.Devices.TryGetValue(key[4..], out var device) && draft.IsDirty(device);
    }

    private void DrawSubRestraintDetail(PluginConfig config, ListDetailItem? item)
    {
        if (item is null)
        {
            IconGlyph.WrappedDisabled("选择束缚或点击「+ 新建」。");
            return;
        }
        if (item.Key == NewRulesOnlyKey)
            DrawRulesOnlyDetail(config, null);
        else if (item.Key.StartsWith("dev:") && config.RestraintMapping.Devices.TryGetValue(item.Key[4..], out var device))
            DrawRulesOnlyDetail(config, device);
        else if (config.RestraintMapping.ConfiguredMods.FirstOrDefault(m => $"mod:{m.Id}" == item.Key) is { } mod)
            DrawSubModDetail(config, mod);
    }

    private static float DetailTileWidth => Scaled(110);

    /// Picture on the left; name, actions and the picture's buttons beside it. The picture buttons stay out of the
    /// picture's column, which would otherwise grow as wide as their row and push everything beside it away.
    private void DrawDetailHeader(string name, string kind, string? imageFile, FontAwesomeIcon? icon, Action? pictureActions, Action headerActions)
    {
        if (!ImGui.BeginTable("##restraintDetailHeader", 2, ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn("picture", ImGuiTableColumnFlags.WidthFixed, DetailTileWidth);
        ImGui.TableSetupColumn("actions", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableNextColumn();
        ImageTile.Draw(imageFile, DetailTileWidth, imageFile is null ? icon : null, "无图片");
        ImGui.TableNextColumn();
        ImGui.TextColored(Theme.AccentHover, name);
        ImGui.TextDisabled(kind);
        headerActions();
        if (pictureActions is not null)
        {
            Section.SubHeading("图片");
            pictureActions();
        }
        ImGui.EndTable();
        ImGui.Spacing();
    }

    private void DrawSubModDetail(PluginConfig config, ConfiguredModRestraint created)
    {
        var key = $"mod:{created.Id}";
        if (SubDraftFor(key) is not { } draft)
            return;
        var missing = !config.RestraintMapping.LocalCatalog.ContainsKey(created.CatalogId);

        var deleted = false;
        DrawDetailHeader(created.Name, "模组束缚", created.ImageFile, FontAwesomeIcon.Image,
            () => ImageTile.DrawPicker(key, created.ImageFile, plugin.FileDialogManager, plugin.Snapshot, file =>
            {
                ImageTile.Delete(created.ThumbnailFile);
                created.ThumbnailFile = null;
                created.ThumbnailTargetBytes = 0;
                created.ImageFile = file;
                config.Save();
            }),
            () =>
            {
                if (missing)
                    Status.Line(StatusKind.Caution, "最新扫描未包含此模组，因此不会导出。");
                // "Delete", not "Remove": this deletes the saved restraint, it doesn't take it off anyone.
                if (ConfirmDelete.Button($"delete_{key}", created.Name))
                {
                    ImageTile.Delete(created.ImageFile);
                    ImageTile.Delete(created.ThumbnailFile);
                    config.RestraintMapping.ConfiguredMods.Remove(created);
                    config.Save();
                    deleted = true;
                }
            });
        if (deleted)
        {
            subRestraintList.Deleted();
            return;
        }

        Section.SubHeading("名称、别名和物品");
        ImGui.InputText($"名称##{key}", ref draft.Name, 80);
        IconGlyph.HelpMarker("此名称供你区分同一模组的不同条目。主人发送的是下方的别名。");
        ImGui.InputTextWithHint($"别名##{key}", "可选", ref draft.Alias, 32);
        IconGlyph.HelpMarker("可选，主人发送此词即可切换束缚。");
        var alias = draft.Alias.Trim();
        DrawReservedWordWarning(alias);
        if (alias.Length > 0
            && (config.RestraintMapping.ConfiguredMods.Any(m => m != created && string.Equals(m.Alias.Trim(), alias, StringComparison.OrdinalIgnoreCase))
                || config.RestraintMapping.Devices.Values.Any(d => string.Equals(d.Name.Trim(), alias, StringComparison.OrdinalIgnoreCase))))
            Status.Line(StatusKind.Caution, "其他束缚已使用此别名，只有其中一个会响应。");
        var catalogEntry = config.RestraintMapping.LocalCatalog.GetValueOrDefault(created.CatalogId);
        TextWithActions($"Glamourer 物品：{(draft.ItemId is { } equippedItem ? PieceLabel(equippedItem, catalogEntry?.ItemNames) : "（未选择）")}", ButtonWidth("选择物品…"));
        if (ImGui.Button($"选择物品…##{key}"))
            plugin.ItemPickerWindow.OpenForItemIds(draft.Name, catalogEntry?.ChangedItemIds.ToHashSet() ?? [], (chosenId, _) => draft.ItemId = chosenId, catalogEntry?.ItemNames);
        if (catalogEntry is not null && draft.ItemId is { } chosenItem && !catalogEntry.ChangedItemIds.Contains((uint)chosenItem))
            Status.Line(StatusKind.Caution, "此模组不再提供此物品，可能已在 Penumbra 中关闭。重新选择前将拒绝应用。");

        Section.SubHeading("限制");
        DrawRestraintRuleCheckboxes(draft.Rules, key, forOwner: false, allowCustomizePreset: true);

        Section.SubHeading("附加状态");
        if (DrawAttachedMoodlePicker(key, draft.Moodle, config, out var modMoodle))
            draft.Moodle = modMoodle;
        DrawRedrawOnApply(key, ref draft.Redraw);

        var invalid = missing ? "最新扫描未包含此模组，请先重新扫描再保存。"
            : draft.Name.Trim().Length == 0 ? "请填写名称。"
            : IsReserved(alias) ? "此别名为主人固定命令的保留字，请改用其他别名。"
            : !(draft.ItemId > 0 && GlamourerIpc.GetItemSlot((uint)draft.ItemId.Value) is not null) || !HasAnyRule(draft.Rules) ? "保存前请选择一件物品和至少一条规则。"
            : !BoundAnimationsConfigured(draft.Rules) ? "保存前请为已勾选的手铐、脚镣或全身束缚规则逐一选择动画。"
            : null;
        DrawSaveBar(key, draft.IsDirty(created), invalid,
            () =>
            {
                draft.Apply(created);
                config.Save();
                subRestraintDraft = RestraintDraft.Load(this, key, created);
            },
            () => subRestraintDraft = RestraintDraft.Load(this, key, created));
    }

    /// `device` null = the new rules-only restraint being drafted.
    private void DrawRulesOnlyDetail(PluginConfig config, RestraintDeviceDefinition? device)
    {
        var key = device is null ? NewRulesOnlyKey : $"dev:{device.Id}";
        if (SubDraftFor(key) is not { } draft)
            return;
        var deleted = false;
        DrawDetailHeader(device?.Name ?? "新建纯规则束缚", "纯规则束缚", null, FontAwesomeIcon.Handcuffs, null, () =>
        {
            if (device is null)
            {
                if (ImGui.Button("取消##newDevice"))
                {
                    creatingRulesOnly = false;
                    deleted = true;
                }
                return;
            }
            if (ConfirmDelete.Button($"delete_dev_{device.Id}", device.Name))
            {
                plugin.RestraintCommand.RemoveDevice(device.Id);
                deleted = true;
            }
        });
        if (deleted)
        {
            subRestraintList.Deleted();
            return;
        }

        if (device?.ItemId is { } deviceItemId)
            IconGlyph.WrappedDisabled($"旧版装备：{device.Slot} · {GetItemName(deviceItemId)}");
        if (device is not null && device.Rules.Any(r =>
                CuffSets.IsCuff(r.Kind) && !string.IsNullOrWhiteSpace(r.AnimationId) && !config.GestureMapping.LocalCatalog.ContainsKey(r.AnimationId)))
            Status.Line(StatusKind.Caution, "镣铐动画已失效，使用前请重新选择。");

        ImGui.InputText("别名##newDevice", ref draft.Alias, 32);
        IconGlyph.HelpMarker("主人发送此词即可切换束缚。");
        var alias = draft.Alias.Trim();
        DrawReservedWordWarning(alias);
        if (DrawAttachedMoodlePicker("newDevice", draft.Moodle, config, out var pickedDeviceMoodle, width: null))
            draft.Moodle = pickedDeviceMoodle;
        DrawRedrawOnApply("newDevice", ref draft.Redraw);

        Section.SubHeading("限制");
        DrawRestraintRuleCheckboxes(draft.Rules, "newDevice", forOwner: false, allowCustomizePreset: true, rulesOnly: true);

        var hasAnyRule = HasAnyRule(draft.Rules);
        var boundAnimationsConfigured = BoundAnimationsConfigured(draft.Rules, rulesOnly: true);
        var duplicateDeviceName = config.RestraintMapping.Devices.Values.Any(d => d.Id != device?.Id && string.Equals(d.Name, alias, StringComparison.OrdinalIgnoreCase))
            || config.RestraintMapping.ConfiguredMods.Any(m => string.Equals(m.Alias.Trim(), alias, StringComparison.OrdinalIgnoreCase));
        // Only measured once the draft is complete; Save is disabled for an unfinished rule anyway.
        var safeDeviceCommand = !hasAnyRule || !boundAnimationsConfigured || CommandSelector.Fits(RestraintCommand.BuildLockCommand(alias, draft.BuildRules()));
        var invalid = alias.Length == 0 ? "请先设置别名。"
            : IsReserved(alias) ? "此别名为主人固定命令的保留字，请改用其他别名。"
            : !hasAnyRule ? "请至少选择一条规则。"
            : !boundAnimationsConfigured ? "选中的动画缺失或已失效，请重新选择或清除。"
            : duplicateDeviceName ? "其他束缚已使用此别名。"
            : !safeDeviceCommand ? "束缚名称和规则过长，超出命令安全长度。"
            : null;
        var dirty = device is null ? alias.Length > 0 || hasAnyRule : draft.IsDirty(device);
        DrawSaveBar(key, dirty, invalid,
            () =>
            {
                if (device is not null)
                {
                    draft.Apply(device);
                    config.Save();
                    subRestraintDraft = RestraintDraft.Load(this, key, device);
                    return;
                }
                if (plugin.RestraintCommand.CaptureDeviceFromItem(null, null, alias, draft.BuildRules(), draft.Moodle)
                    && config.RestraintMapping.Devices.Values.FirstOrDefault(d => d.Name == alias) is { } added)
                {
                    added.RedrawOnApply = draft.Redraw;
                    config.Save();
                    creatingRulesOnly = false;
                    subRestraintDraft = RestraintDraft.Load(this, $"dev:{added.Id}", added);
                    subRestraintList.Select($"dev:{added.Id}");
                }
            },
            () => subRestraintDraft = device is null ? new RestraintDraft(this, key, rulesOnly: true) : RestraintDraft.Load(this, key, device),
            device is null ? "添加束缚" : "保存");
    }

    /// Only changes what this client draws; the restraint's rules keep applying with its cuffs hidden.
    private static void DrawDrawnRestraintsSection(PluginConfig config)
    {
        using var box = Section.Begin("restraintAppearance", "束缚外观");
        var show = config.ShowDrawnRestraints;
        if (ImGui.Checkbox("显示绘制的束缚", ref show))
        {
            config.ShowDrawnRestraints = show;
            config.Save();
        }
        IconGlyph.HelpMarker("为手铐、脚镣和全身束缚绘制镣铐和锁链。仅影响本地显示，隐藏不会解除束缚。");

        using var disabled = ImRaii.Disabled(!config.ShowDrawnRestraints);
        var color = config.RestraintColor;
        if (ImGui.ColorEdit3("颜色##restraintAppearance", ref color, ImGuiColorEditFlags.NoInputs))
        {
            config.RestraintColor = color;
            config.Save();
        }
        ContinueRowOrWrap(ButtonWidth("重置"));
        if (ImGui.Button("重置##restraintAppearance"))
        {
            config.RestraintColor = PluginConfig.DefaultRestraintColor;
            config.RestraintBrightness = 1f;
            config.RestraintOpacity = 1f;
            config.Save();
        }

        var brightness = (int)MathF.Round(config.RestraintBrightness * 100f);
        ItemWidth(200);
        if (ImGui.SliderInt("亮度##restraintAppearance", ref brightness, (int)(PluginConfig.MinLeashBrightness * 100f), 100, "%d%%"))
        {
            config.RestraintBrightness = brightness / 100f;
            config.Save();
        }

        var opacity = (int)MathF.Round(config.RestraintOpacity * 100f);
        ItemWidth(200);
        if (ImGui.SliderInt("不透明度##restraintAppearance", ref opacity, (int)(PluginConfig.MinLeashOpacity * 100f), 100, "%d%%"))
        {
            config.RestraintOpacity = opacity / 100f;
            config.Save();
        }
    }
}
