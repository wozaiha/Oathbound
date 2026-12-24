using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Glamourer.Api.Enums;

namespace Oathbound.Plugin.UI;

/// Pick any equippable item for a slot, owned or not - SetItemOnce applies any valid item id.
public sealed class ItemPickerWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private string search = "";
    private Action<uint, string>? onChosen;
    private ApiEquipSlot slot;
    private List<(uint ItemId, string Name)> slotItems = [];
    /// Piece name to the game item it is, shown under the name when they differ.
    private Dictionary<uint, string> gameNames = [];
    private string? modLabel;

    public ItemPickerWindow(Plugin plugin) : base("选择物品###CollarItemPicker")
    {
        this.plugin = plugin;
        Flags = ImGuiWindowFlags.NoCollapse;
        Size = new Vector2(560, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 360), MaximumSize = new Vector2(900, 1000) };
    }

    /// Filtered once per Open: the Item sheet has tens of thousands of rows, only a few hundred per slot.
    public void Open(ApiEquipSlot slot, Action<uint, string> chosen)
    {
        this.slot = slot;
        modLabel = null;
        onChosen = chosen;
        search = "";
        slotItems = EnumerateSlotItems(slot);
        gameNames = [];
        IsOpen = true;
    }

    public void Open(Action<uint, string> chosen)
    {
        this.slot = default;
        modLabel = null;
        onChosen = chosen;
        search = "";
        slotItems = EnumerateAllItems();
        gameNames = [];
        IsOpen = true;
    }

    public void OpenForPenumbraMod(string directory, string name, Action<uint, string> chosen)
    {
        this.slot = default;
        modLabel = name;
        onChosen = chosen;
        search = "";
        var ids = plugin.PenumbraIpc.TryGetChangedItemIds(directory, name);
        OpenForItemIds(name, ids, chosen);
    }

    /// `pieceNames` (item id as text to piece name) comes from the Sub's scan; unnamed items show their game name.
    public void OpenForItemIds(string name, IReadOnlySet<uint> ids, Action<uint, string> chosen, IReadOnlyDictionary<string, string>? pieceNames = null)
    {
        this.slot = default;
        modLabel = name;
        onChosen = chosen;
        search = "";
        var pieces = Commands.RestraintPieceNamer.ListPieces(ids, pieceNames);
        slotItems = pieces.Select(p => (p.ItemId, p.Name)).ToList();
        gameNames = pieces.Where(p => p.Name != p.GameName).ToDictionary(p => p.ItemId, p => p.GameName);
        IsOpen = true;
    }

    public void Dispose() { }

    private static List<(uint ItemId, string Name)> EnumerateSlotItems(ApiEquipSlot slot)
    {
        var sheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        var results = new List<(uint, string)>();
        foreach (var item in sheet)
        {
            if (!MatchesSlot(item, slot))
                continue;
            var name = item.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name))
                continue;
            results.Add((item.RowId, name));
        }
        return results.OrderBy(i => i.Item2, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<(uint ItemId, string Name)> EnumerateAllItems()
    {
        var sheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        return sheet.Where(item => item.EquipSlotCategory.ValueNullable is not null)
            .Select(item => (ItemId: item.RowId, Name: item.Name.ExtractText()))
            .Where(item => !string.IsNullOrWhiteSpace(item.Name))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// Each lockable slot maps to one non-zero EquipSlotCategory field.
    private static bool MatchesSlot(Lumina.Excel.Sheets.Item item, ApiEquipSlot slot)
    {
        var category = item.EquipSlotCategory.ValueNullable;
        if (category is null)
            return false;

        return slot switch
        {
            ApiEquipSlot.Head => category.Value.Head != 0,
            ApiEquipSlot.Body => category.Value.Body != 0,
            ApiEquipSlot.Hands => category.Value.Gloves != 0,
            ApiEquipSlot.Legs => category.Value.Legs != 0,
            ApiEquipSlot.Feet => category.Value.Feet != 0,
            ApiEquipSlot.Ears => category.Value.Ears != 0,
            ApiEquipSlot.Neck => category.Value.Neck != 0,
            ApiEquipSlot.Wrists => category.Value.Wrists != 0,
            ApiEquipSlot.RFinger => category.Value.FingerR != 0,
            ApiEquipSlot.LFinger => category.Value.FingerL != 0,
            _ => false,
        };
    }

    public override void PreDraw() => Theme.PushWindowStyle();
    public override void PostDraw() => Theme.PopWindowStyle();

    public override void Draw()
    {
        IconGlyph.Text(FontAwesomeIcon.Tshirt, modLabel is not null ? $"已修改的物品 · {modLabel}" : slot == default ? "物品库" : $"物品库 · {slot}");
        ImGui.SameLine();
        IconGlyph.WrappedDisabled("可选择适用于此装备栏的任意物品，无需装备或持有。");
        using var card = Card.Begin("itemPickerCard", noScroll: true);

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##itemPickerSearch", "搜索物品名称…", ref search, 128);

        var filter = search.Trim();
        var visible = filter.Length == 0
            ? slotItems
            : slotItems.Where(i => i.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || gameNames.TryGetValue(i.ItemId, out var game) && game.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        IconGlyph.WrappedDisabled(modLabel is not null ? $"显示 {visible.Count} / 模组修改的 {slotItems.Count} 件装备" : slot == default ? $"显示 {visible.Count} / 共 {slotItems.Count} 件装备" : $"显示 {visible.Count} / 适用于 {slot} 的 {slotItems.Count} 件装备");
        ImGui.Separator();
        using var child = ImRaii.Child("itemPickerResults", Vector2.Zero, false);
        if (visible.Count == 0) { IconGlyph.WrappedDisabled("没有匹配的物品。"); return; }

        foreach (var (itemId, name) in visible)
        {
            Layout.TextWithActions(name, Layout.ButtonWidth("选择"));
            if (ImGui.Button($"选择##itemPicker_{itemId}"))
            {
                onChosen?.Invoke(itemId, name);
                IsOpen = false;
            }
            if (gameNames.TryGetValue(itemId, out var gameName))
                ImGui.TextDisabled($"  {gameName}");
        }
    }
}
