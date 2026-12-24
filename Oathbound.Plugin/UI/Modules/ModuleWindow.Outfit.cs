using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Ipc;
using Oathbound.Plugin.Safety;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Glamourer.Api.Enums;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

public sealed partial class ModuleWindow
{
    private string newOutfitAlias = "";
    private int newOutfitDesignIndex;
    private AttachedMoodleRef? newOutfitMoodle;

    private bool newOutfitLocked = true;

    private readonly ListDetail outfitList = new();
    private bool creatingOutfitAlias;
    private const string NewOutfitKey = "new:outfit";

    private void DrawWardrobeModule()
    {
        var config = plugin.Configuration;
        IconGlyph.WrappedDisabled("设计文件夹和扫描功能位于同步模块。请在下方设置套装别名。");

        using (Section.Begin("outfitFixed", "固定指令"))
        {
            DrawFixedWord("解锁套装", ControlWords.Unlock);
            IconGlyph.HelpMarker("主人发送此指令可解锁当前套装并移除附加状态。外观保持不变。此指令不能重命名。");
        }

        var outfits = config.Aliases.Outfits;
        var items = outfits.Select((o, i) => new ListDetailItem($"alias:{i}", o.Alias, o.Locked ? "已锁定" : null)).ToList();
        if (creatingOutfitAlias)
            items.Add(new ListDetailItem(NewOutfitKey, "新建套装别名"));

        using (Section.Begin("outfitAliases", "你的套装别名"))
        {
            outfitList.Draw("outfits", items, DrawOutfitToolbar, item => DrawOutfitDetail(config, item),
                () => outfitList.Selected == NewOutfitKey && newOutfitAlias.Trim().Length > 0,
                item =>
                {
                    if (item?.Key != NewOutfitKey)
                        creatingOutfitAlias = false;
                },
                "暂无套装别名，点击「+ 新建」添加。");
        }
    }

    private void DrawOutfitToolbar()
    {
        if (!ImGui.Button("+ 新建##outfitAlias"))
            return;
        creatingOutfitAlias = true;
        newOutfitAlias = "";
        newOutfitMoodle = null;
        newOutfitLocked = true;
        outfitList.Select(NewOutfitKey);
    }

    private void DrawOutfitDetail(PluginConfig config, ListDetailItem? item)
    {
        var designs = config.WardrobeMapping.LocalDesigns.Values.ToList();
        var designNames = designs.Select(d => d.Name).ToArray();
        if (item is null)
        {
            IconGlyph.WrappedDisabled("选择套装别名或点击「+ 新建」。");
            return;
        }

        if (item.Key == NewOutfitKey)
        {
            DrawOutfitAddForm(config, designs, designNames);
            return;
        }

        var outfits = config.Aliases.Outfits;
        if (!int.TryParse(item.Key["alias:".Length..], out var index) || index >= outfits.Count)
            return;
        var o = outfits[index];
        ImGui.PushID($"outfitAlias_{index}");
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.AccentHover, o.Alias);
        ImGui.SameLine();
        if (ConfirmDelete.Button("delete", o.Alias))
        {
            outfits.RemoveAt(index);
            config.Save();
            outfitList.Deleted();
            ImGui.PopID();
            return;
        }

        if (DrawDeferredTextInput("别名##outfitAliasEdit", (o, "alias"), o.Alias, 32, out var aliasBuffer) && aliasBuffer.Trim().Length > 0 && !IsReserved(aliasBuffer))
        {
            o.Alias = aliasBuffer.Trim();
            config.Save();
        }
        IconGlyph.HelpMarker("主人发送此短语即可应用套装。");

        var designIndex = designs.FindIndex(d => d.DesignId == o.DesignId);
        if (designs.Count > 0 && ImGui.Combo("设计##outfitAliasEdit", ref designIndex, designNames, designNames.Length) && designIndex >= 0)
        {
            o.DesignId = designs[designIndex].DesignId;
            o.DesignName = designs[designIndex].Name;
            config.Save();
        }
        if (designIndex < 0)
            IconGlyph.WrappedDisabled($"设计：{o.DesignName}（最新扫描未找到）");

        var locked = o.Locked;
        if (ImGui.Checkbox("锁定##outfitAliasEdit", ref locked))
        {
            o.Locked = locked;
            config.Save();
        }
        IconGlyph.HelpMarker("锁定设计占用的装备栏，解锁后才能更改。");

        if (DrawAttachedMoodlePicker($"outfitAlias_{index}", o.AttachedMoodle, config, out var aliasMoodle))
        {
            o.AttachedMoodle = aliasMoodle;
            config.Save();
        }
        ImGui.PopID();
    }

    private void DrawOutfitAddForm(PluginConfig config, List<WardrobeDesignEntry> designs, string[] designNames)
    {
        if (designs.Count == 0)
        {
            DrawGoToSyncTabPrompt("尚未扫描到设计。");
            return;
        }

        using (Section.Begin("outfitAdd", "添加套装别名"))
        {
            newOutfitDesignIndex = Math.Clamp(newOutfitDesignIndex, 0, designNames.Length - 1);
            ImGui.InputText("别名##newOutfit", ref newOutfitAlias, 32);
            IconGlyph.HelpMarker("主人发送此短语即可应用套装。");
            ImGui.Combo("设计##newOutfit", ref newOutfitDesignIndex, designNames, designNames.Length);
            IconGlyph.HelpMarker("此别名对应的 Glamourer 设计。若找不到请重新扫描。");
            if (DrawAttachedMoodlePicker("newOutfit", newOutfitMoodle, config, out var pickedOutfitMoodle, width: null))
                newOutfitMoodle = pickedOutfitMoodle;
            ImGui.Checkbox("锁定##newOutfit", ref newOutfitLocked);
            IconGlyph.HelpMarker("锁定设计占用的装备栏，解锁后才能更改。");
            DrawReservedWordWarning(newOutfitAlias);
            if (ImGui.Button("添加套装别名") && newOutfitAlias.Trim().Length > 0 && !IsReserved(newOutfitAlias))
            {
                var design = designs[newOutfitDesignIndex];
                config.Aliases.Outfits.Add(new OutfitAliasDefinition
                {
                    Alias = newOutfitAlias.Trim(),
                    DesignId = design.DesignId,
                    DesignName = design.Name,
                    Locked = newOutfitLocked,
                    AttachedMoodle = newOutfitMoodle,
                });
                config.Save();
                newOutfitAlias = "";
                newOutfitMoodle = null;
                creatingOutfitAlias = false;
                outfitList.Select($"alias:{config.Aliases.Outfits.Count - 1}");
            }
        }
    }

    private void DrawOutfitQuickSection(bool canSend)
    {
        DrawOutfitQuickSectionBody(canSend);
    }

    private void DrawOutfitQuickSectionBody(bool canSend)
    {
        var quick = plugin.Configuration.QuickCommands.Outfits;
        DrawCommandRow("outfitQuickFixed", canSend, new RowCommand("解锁套装", "outfit unlock", FixedActionIds.UnlockOutfit, "允许服从者再次更换套装。"));
        DrawOutfitStripSection(canSend);

        if (quick.Count == 0)
        {
            DrawGoToSyncTabPrompt("尚未导入套装。");
            return;
        }

        using var _ = Section.Begin("outfitQuickList", "服从者的套装");
        DrawSavedQuickListDetail("outfitQuick", quick, canSend,
            cmd => new ListDetailItem("", cmd.Label, OwnerLockOption.IsOutfitNotLocked(cmd) ? "未锁定" : null),
            "尚未导入套装。");
    }

    private const string OutfitStripNeedsUpdate = "服从者需更新 Oathbound 才能使用单件脱衣功能。";

    /// One piece at a time only: there is deliberately no button that strips every slot.
    private void DrawOutfitStripSection(bool canSend)
    {
        using var _ = Section.Begin("outfitStrip", "脱下单件装备");
        var pairing = plugin.Configuration.GetActivePairing() is { Direction: PairingDirection.OwnerSide, IsPaired: true } p ? p : null;
        var supported = pairing?.PeerOutfitStrip == true;
        if (pairing is not null && !supported)
        {
            Status.Line(StatusKind.Caution, OutfitStripNeedsUpdate);
            return;
        }
        var blocked = !canSend ? SendReadiness.NoSubReason : null;
        var stripped = (pairing is null ? null : plugin.OwnerStatusEstimates.ForBanner(pairing)?.StrippedSlots)
            ?? new HashSet<ApiEquipSlot>();

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var labelWidth = GearSlots.Strippable.Max(s => ImGui.CalcTextSize(StripSlotLabel(s)).X);
        var rowWidth = labelWidth + spacing + ActionsWidth("脱衣") + spacing + ImGui.CalcTextSize(StripOffTag).X;
        var startX = ImGui.GetCursorPosX();
        var fullWidth = ImGui.GetContentRegionAvail().X;
        var columnGap = Scaled(24);
        // Gear on the left, accessories on the right, like the game's character panel; one column when narrow.
        var twoColumns = fullWidth >= rowWidth * 2 + columnGap;
        var half = GearSlots.Strippable.Count / 2;

        if (twoColumns)
        {
            for (var i = 0; i < half; i++)
            {
                DrawStripRow(GearSlots.Strippable[i], startX, labelWidth, stripped, blocked);
                ImGui.SameLine(startX + rowWidth + columnGap);
                DrawStripRow(GearSlots.Strippable[i + half], startX + rowWidth + columnGap, labelWidth, stripped, blocked);
            }
        }
        else
        {
            foreach (var slot in GearSlots.Strippable)
                DrawStripRow(slot, startX, labelWidth, stripped, blocked);
        }

        ImGui.Spacing();
        var count = stripped.Count;
        var dressAllWidth = ActionsWidth("穿回全部装备");
        if (count > 0)
        {
            ImGui.AlignTextToFramePadding();
            Status.Inline(StatusKind.Info, count == 1 ? "已脱下 1 件" : $"已脱下 {count} 件");
            ImGui.SameLine();
        }
        // Always available: the estimate can miss a piece the Sub put back on (or didn't) themselves.
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), startX + fullWidth - dressAllWidth));
        SendButton.Draw(plugin, new SendSpec("outfitDressAll", "穿回全部装备")
        {
            Command = plugin.CommandComposer.OutfitDress(null),
            Help = "穿回你脱下的所有装备。",
            BlockedReason = blocked,
        });
    }

    private const string StripOffTag = "已脱下";

    private static string StripSlotLabel(ApiEquipSlot slot)
    {
        var name = GearSlots.SlotName(slot);
        return char.ToUpperInvariant(name[0]) + name[1..];
    }

    /// One button per slot, following the estimate: Strip while the piece is on, Dress once it's off.
    private void DrawStripRow(ApiEquipSlot slot, float x, float labelWidth, IReadOnlySet<ApiEquipSlot> stripped, string? blocked)
    {
        var name = GearSlots.SlotName(slot);
        var word = GearSlots.WireWord(slot);
        var isStripped = stripped.Contains(slot);
        ImGui.SetCursorPosX(x);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(StripSlotLabel(slot));
        ImGui.SameLine(x + labelWidth + ImGui.GetStyle().ItemSpacing.X);
        var spec = isStripped
            ? new SendSpec($"outfitDress_{word}", "穿上")
            {
                Command = plugin.CommandComposer.OutfitDress(slot),
                Help = $"穿回服从者原本穿戴的{name}装备。",
                BlockedReason = blocked,
            }
            : new SendSpec($"outfitStrip_{word}", "脱衣")
            {
                Command = plugin.CommandComposer.OutfitStrip(slot),
                Help = $"脱下服从者的{name}装备，直到你重新穿回、解锁或还原。",
                BlockedReason = blocked,
            };
        SendButton.Draw(plugin, spec);
        if (isStripped)
        {
            ImGui.SameLine();
            Status.Inline(StatusKind.Info, StripOffTag);
        }
    }
}
