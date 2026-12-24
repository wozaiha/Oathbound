using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.UI;

/// The Owner's saved commands, searchable and grouped by category, for attaching one to something else.
public sealed class CommandPickerWindow : Window, IDisposable
{
    private const string AllCategories = "全部";

    private readonly Plugin plugin;
    private string search = "";
    private string category = AllCategories;
    private string purpose = "";
    private Action<QuickCommand>? onSelected;

    public CommandPickerWindow(Plugin plugin) : base("选择命令###CollarCommandPicker")
    {
        this.plugin = plugin;
        Flags = ImGuiWindowFlags.NoCollapse;
        Size = new Vector2(440, 480);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(320, 260), MaximumSize = new Vector2(800, 1000) };
    }

    /// `purpose` is one line saying what the command is for.
    public void Open(string purpose, Action<QuickCommand> selected)
    {
        this.purpose = purpose;
        onSelected = selected;
        IsOpen = true;
    }

    public void Dispose() { }

    public override void PreDraw() => Theme.PushWindowStyle();
    public override void PostDraw() => Theme.PopWindowStyle();

    public override void OnClose() => onSelected = null;

    public override void Draw()
    {
        IconGlyph.Text(FontAwesomeIcon.Terminal, "你的命令");
        if (purpose.Length > 0)
            IconGlyph.WrappedDisabled(purpose);
        using var card = Card.Begin("commandPickerCard", noScroll: true);

        // A pick-at-send restraint is offered once per piece, so what's chosen always sends one.
        var groups = QuickAccessMenu.CategorizedAll(plugin.Configuration.QuickCommands)
            .Select(g => (g.Label, Commands: g.Commands
                .SelectMany(c => RestraintPieces.IsPickAtSend(c) ? RestraintPieces.Expand(plugin.Configuration, c) : [c]).ToList()))
            .Where(g => g.Commands.Count > 0).ToList();
        if (groups.Count == 0)
        {
            IconGlyph.WrappedDisabled("暂无已保存的命令，请先在模块中保存。");
            return;
        }

        var categories = new[] { AllCategories }.Concat(groups.Select(g => g.Label)).ToArray();
        var index = Math.Max(0, Array.IndexOf(categories, category));
        Layout.ItemWidth(160);
        if (ImGui.Combo("##commandPickerCategory", ref index, categories, categories.Length))
            category = categories[index];
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##commandPickerSearch", "搜索命令…", ref search, 128);

        var filter = search.Trim();
        var visible = groups
            .Where(g => category == AllCategories || g.Label == category)
            .Select(g => (g.Label, Commands: g.Commands.Where(c => filter.Length == 0 || c.Label.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList()))
            .Where(g => g.Commands.Count > 0)
            .ToList();
        var total = groups.Sum(g => g.Commands.Count);
        IconGlyph.WrappedDisabled($"显示 {visible.Sum(g => g.Commands.Count)} / 共 {total} 条命令");
        ImGui.Separator();

        using var list = ImRaii.Child("##commandPickerList", new Vector2(-1, -1));
        if (!list)
            return;
        if (visible.Count == 0)
        {
            IconGlyph.WrappedDisabled("没有匹配的命令。");
            return;
        }
        foreach (var (label, commands) in visible)
        {
            Section.SubHeading(label);
            foreach (var cmd in commands)
            {
                if (ImGui.Button($"选择##commandPicker_{label}_{cmd.Label}_{cmd.Command}"))
                {
                    onSelected?.Invoke(cmd);
                    IsOpen = false;
                }
                ImGui.SameLine();
                ImGui.TextUnformatted(cmd.Label);
            }
        }
    }
}
