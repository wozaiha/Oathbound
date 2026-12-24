using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;

namespace Oathbound.Plugin.Ipc;

public enum DependencyId
{
    Glamourer,
    Penumbra,
    Honorific,
    Moodles,
    CustomizePlus,
    Lifestream,
    Vnavmesh,
    Intiface,
    SimpleHeels,
}

public enum DependencyState
{
    Ready,
    NotInstalled,
    Disabled,
    NotResponding,
    /// Intiface only: we can't tell whether the app is installed, only whether it's connected.
    NotConnected,
}

public sealed record DependencyInfo(DependencyId Id, string Name, string Purpose, string WhoNeedsIt);

/// Whether each external plugin/app is usable, for the UI only - command handlers keep their own probes. A working
/// probe always wins over the installed list. Recomputed on plugin changes and at most every RefreshInterval.
public sealed class DependencyStatusService : IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    public static readonly IReadOnlyList<DependencyInfo> All =
    [
        new(DependencyId.Glamourer, "Glamourer", "套装、束缚装备、项圈部件，以及反应中的套装和物品操作", "服从者必需，主人发送命令无需安装。"),
        new(DependencyId.Penumbra, "Penumbra", "动画、模组束缚和反应中的模组操作", "服从者必需，主人发送命令无需安装。"),
        new(DependencyId.Honorific, "Honorific", "称号", "服从者使用称号时需要，主人发送命令无需安装。"),
        new(DependencyId.Moodles, "Moodles", "状态效果、附加状态和反应中的状态操作", "服从者可选，主人发送命令无需安装。"),
        new(DependencyId.CustomizePlus, "Customize+", "束缚中的口塞预设", "服从者可选，主人发送命令无需安装。"),
        new(DependencyId.Lifestream, "Lifestream", "传送（跨服、以太之光及住宅区移动）", "服从者使用传送时需要，主人发送传送命令无需安装。"),
        new(DependencyId.Vnavmesh, "vnavmesh", "传送（导航至主人身边）", "服从者使用传送时需要，主人发送传送命令无需安装。"),
        new(DependencyId.Intiface, "Intiface Central", "玩具控制（通过玩具控制模块连接的桌面应用）", "服从者使用玩具时需要。"),
        new(DependencyId.SimpleHeels, "SimpleHeels", "与同步的 Oathbound 玩家互相显示牵引绳和状态图标", "双方均为可选。安装期间会始终共享你的牵引绳和状态图标。"),
    ];

    private static readonly Dictionary<DependencyId, string> InternalNames = new()
    {
        [DependencyId.Glamourer] = "Glamourer",
        [DependencyId.Penumbra] = "Penumbra",
        [DependencyId.Honorific] = "Honorific",
        [DependencyId.Moodles] = "Moodles",
        [DependencyId.CustomizePlus] = "CustomizePlus",
        [DependencyId.Lifestream] = "Lifestream",
        [DependencyId.Vnavmesh] = "vnavmesh",
        [DependencyId.SimpleHeels] = "SimpleHeels",
    };


    private readonly Dictionary<DependencyId, Func<bool>> probes;
    private readonly Func<bool> intifaceConnected;
    private readonly Dictionary<DependencyId, DependencyState> states = new();
    private DateTime lastRefresh = DateTime.MinValue;
    private bool dirty = true;

    public DependencyStatusService(GlamourerIpc glamourer, PenumbraIpc penumbra, HonorificIpc honorific, MoodlesIpc moodles, CustomizePlusIpc customizePlus, LifestreamIpc lifestream, VnavmeshIpc vnavmesh, IntifaceIpc intiface, SimpleHeelsIpc simpleHeels)
    {
        probes = new()
        {
            [DependencyId.Glamourer] = () => glamourer.IsAvailable,
            [DependencyId.Penumbra] = () => penumbra.IsAvailable,
            [DependencyId.Honorific] = () => honorific.IsAvailable,
            [DependencyId.Moodles] = () => moodles.IsAvailable,
            [DependencyId.CustomizePlus] = () => customizePlus.IsAvailable,
            [DependencyId.Lifestream] = () => lifestream.IsAvailable,
            [DependencyId.Vnavmesh] = () => vnavmesh.IsAvailable,
            [DependencyId.SimpleHeels] = () => simpleHeels.IsAvailable,
        };
        intifaceConnected = () => intiface.IsConnected;
        Plugin.PluginInterface.ActivePluginsChanged += OnActivePluginsChanged;
    }

    public void Dispose() => Plugin.PluginInterface.ActivePluginsChanged -= OnActivePluginsChanged;

    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs args) => dirty = true;

    public DependencyState Get(DependencyId id)
    {
        EnsureFresh();
        return states.TryGetValue(id, out var state) ? state : DependencyState.NotInstalled;
    }

    public bool IsReady(DependencyId id) => Get(id) == DependencyState.Ready;

    public IReadOnlyList<DependencyId> Missing(IEnumerable<DependencyId> required) => required.Where(id => !IsReady(id)).ToList();

    /// e.g. "Requires Honorific (installed but disabled).", or null.
    public string? MissingReason(IEnumerable<DependencyId> required)
    {
        var missing = Missing(required);
        if (missing.Count == 0)
            return null;
        return "Requires " + string.Join(" and ", missing.Select(id => $"{Info(id).Name} ({Describe(Get(id))})")) + ".";
    }

    public static DependencyInfo Info(DependencyId id) => All.First(d => d.Id == id);

    public static string Describe(DependencyState state) => state switch
    {
        DependencyState.Ready => "已检测到",
        DependencyState.NotInstalled => "未安装",
        DependencyState.Disabled => "已安装但未启用",
        DependencyState.NotResponding => "已加载但无响应，可能版本不兼容",
        DependencyState.NotConnected => "未连接",
        _ => "未知",
    };

    private void EnsureFresh()
    {
        var now = DateTime.UtcNow;
        if (!dirty && now - lastRefresh < RefreshInterval)
            return;
        dirty = false;
        lastRefresh = now;

        var installed = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var plugin in Plugin.PluginInterface.InstalledPlugins)
                installed[plugin.InternalName] = installed.GetValueOrDefault(plugin.InternalName) || plugin.IsLoaded;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Dependency status: couldn't read the installed plugin list.");
        }

        foreach (var (id, probe) in probes)
            states[id] = Resolve(probe, installed, InternalNames[id]);

        states[DependencyId.Intiface] = SafeProbe(intifaceConnected) ? DependencyState.Ready : DependencyState.NotConnected;
    }

    /// A working probe wins; otherwise the installed list says why it's missing.
    private static DependencyState Resolve(Func<bool> probe, Dictionary<string, bool> installed, string internalName)
    {
        if (SafeProbe(probe))
            return DependencyState.Ready;
        if (!installed.TryGetValue(internalName, out var loaded))
            return DependencyState.NotInstalled;
        return loaded ? DependencyState.NotResponding : DependencyState.Disabled;
    }

    private static bool SafeProbe(Func<bool> probe)
    {
        try { return probe(); } catch { return false; }
    }
}
