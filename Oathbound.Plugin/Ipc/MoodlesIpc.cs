using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Ipc;
using ECommons.GameHelpers;
using Oathbound.Plugin.Commands;
using MoodleTuple = (int Version, System.Guid GUID, int IconID, string Title, string Description, string CustomVFXPath, long ExpireTicks,
    Oathbound.Plugin.Ipc.MoodlesStatusType Type, int Stacks, int StackSteps, uint Modifiers, System.Guid ChainedStatus,
    Oathbound.Plugin.Ipc.MoodlesChainTrigger ChainTrigger, string Applier, string Dispeller, bool Permanent);

namespace Oathbound.Plugin.Ipc;

public readonly record struct MoodlesStatus(Guid Id, string Name);

/// Copies of Moodles' own enums, same values; Dalamud's call gate converts across the assembly boundary.
public enum MoodlesStatusType { Positive, Negative, Special }
public enum MoodlesChainTrigger { Dispel, HitMaxStacks, TimerExpired }
public enum MoodlesScanStatus { Success, Unavailable, Failed }
public readonly record struct MoodlesScanResult(MoodlesScanStatus Status, IReadOnlyList<MoodlesStatus> Statuses, string? Error = null);

/// Mirrors Moodles' IPC surface. Reads individual statuses, not presets. Player operations take the status GUID,
/// then the IPlayerCharacter.
public sealed class MoodlesIpc
{
    private readonly ICallGateSubscriber<List<(Guid ID, uint IconID, string FullPath, string Title)>> getRegisteredMoodles;
    private readonly ICallGateSubscriber<Guid, IPlayerCharacter, object> addOrUpdateMoodleByPlayer;
    private readonly ICallGateSubscriber<IPlayerCharacter, object> clearStatusManagerByPlayer;
    private readonly ICallGateSubscriber<Guid, IPlayerCharacter, object> removeMoodleByPlayer;
    private readonly ICallGateSubscriber<MoodleTuple, IPlayerCharacter, object> addOrUpdateMoodleByDataByPlayer;
    private readonly ICallGateSubscriber<List<MoodleTuple>> getClientStatusManagerInfo;

    /// Moodles' status tuple version this matches.
    private const int MoodleTupleVersion = 2;

    /// Probes the status list the catalog scan uses; any exception means unavailable.
    public bool IsAvailable { get { try { getRegisteredMoodles.InvokeFunc(); return true; } catch { return false; } } }

    public MoodlesIpc()
    {
        getRegisteredMoodles = Plugin.PluginInterface.GetIpcSubscriber<List<(Guid, uint, string, string)>>("Moodles.GetRegisteredMoodlesV2");
        addOrUpdateMoodleByPlayer = Plugin.PluginInterface.GetIpcSubscriber<Guid, IPlayerCharacter, object>("Moodles.AddOrUpdateMoodleByPlayerV2");
        removeMoodleByPlayer = Plugin.PluginInterface.GetIpcSubscriber<Guid, IPlayerCharacter, object>("Moodles.RemoveMoodleByPlayerV2");
        clearStatusManagerByPlayer = Plugin.PluginInterface.GetIpcSubscriber<IPlayerCharacter, object>("Moodles.ClearStatusManagerByPlayerV2");
        addOrUpdateMoodleByDataByPlayer = Plugin.PluginInterface.GetIpcSubscriber<MoodleTuple, IPlayerCharacter, object>("Moodles.AddOrUpdateMoodleByDataByPlayerV2");
        getClientStatusManagerInfo = Plugin.PluginInterface.GetIpcSubscriber<List<MoodleTuple>>("Moodles.GetClientStatusManagerInfoV2");
    }

    /// Applies a moodle from its data, never touching the library. `applier` is `Name@World`, which Moodles checks
    /// against its own allow list (friends, party or everyone) and drops silently on a miss - so the result is
    /// read back. Null on success, otherwise why not.
    public string? ApplyData(CustomMoodle moodle, string applier)
    {
        var player = Player.Object;
        if (player is null)
            return "你的角色尚未就绪。";
        MoodleTuple data = (MoodleTupleVersion, moodle.Id, moodle.IconId, moodle.Title, moodle.Description, "",
            moodle.Seconds == 0 ? -1L : moodle.Seconds * 1000L, (MoodlesStatusType)moodle.Kind, 1, 0, 0u, Guid.Empty,
            MoodlesChainTrigger.Dispel, applier, "", false);
        try
        {
            addOrUpdateMoodleByDataByPlayer.InvokeAction(data, player);
            if (getClientStatusManagerInfo.InvokeFunc().Any(s => s.GUID == moodle.Id))
                return null;
            return "Moodles 拒绝了请求。请在 Moodles 设置中开启「Allow other plugins apply Moodles.」，并允许主人所属的分组（好友、队员或所有人）。";
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Failed to apply a custom moodle.");
            return "Moodles 不可用或版本过旧，不支持主人自定义状态效果。";
        }
    }

    /// Why the last built-in moodle didn't go on, for Settings. Null once one is accepted.
    public string? BuiltinProblem { get; private set; }

    /// One of Oathbound's own moodles, applied as the Sub themself. False if it isn't a built-in or didn't go on.
    public bool ApplyBuiltin(Guid id)
    {
        var player = Player.Object;
        if (player is null || !BuiltinMoodles.TryGet(id, out var moodle))
            return false;
        var applier = player.HomeWorld.IsValid ? $"{player.Name.TextValue}@{player.HomeWorld.Value.Name.ExtractText()}" : player.Name.TextValue;
        MoodleTuple data = (MoodleTupleVersion, moodle.Id, moodle.IconId, moodle.Title, moodle.Description, "", -1L,
            (MoodlesStatusType)moodle.Kind, 1, 0, 0u, Guid.Empty, MoodlesChainTrigger.Dispel, applier, "", false);
        try
        {
            addOrUpdateMoodleByDataByPlayer.InvokeAction(data, player);
            if (getClientStatusManagerInfo.InvokeFunc().Any(s => s.GUID == moodle.Id))
            {
                BuiltinProblem = null;
                return true;
            }
            BuiltinProblem = "Moodles 拒绝了 Oathbound 的状态。请在 Moodles 设置中开启「Allow other plugins apply Moodles.」。";
            return false;
        }
        catch (Dalamud.Plugin.Ipc.Exceptions.IpcNotReadyError)
        {
            // Not installed is the Sub's choice, not a problem; this runs on the collar's and cage's timers.
            BuiltinProblem = null;
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Failed to apply one of Oathbound's moodles.");
            BuiltinProblem = "Moodles 不可用或版本不受支持。";
            return false;
        }
    }

    public MoodlesScanResult GetOwnStatuses()
    {
        try
        {
            var statuses = getRegisteredMoodles.InvokeFunc().Select(s => new MoodlesStatus(s.ID, s.Title)).ToList();
            return new MoodlesScanResult(MoodlesScanStatus.Success, statuses);
        }
        catch (Dalamud.Plugin.Ipc.Exceptions.IpcNotReadyError ex)
        {
            Plugin.Log.Warning(ex, "Moodles is not available while reading statuses.");
            return new MoodlesScanResult(MoodlesScanStatus.Unavailable, [], "Moodles 未安装或尚未就绪。");
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Failed to read the local Moodles status library.");
            return new MoodlesScanResult(MoodlesScanStatus.Failed, [], ex.Message);
        }
    }

    /// Null when Moodles can't be asked.
    public HashSet<Guid>? GetActiveStatusIds()
    {
        try { return getClientStatusManagerInfo.InvokeFunc().Select(s => s.GUID).ToHashSet(); }
        catch { return null; }
    }

    public bool ApplyStatus(Guid statusId)
    {
        var player = Player.Object;
        if (player is null) return false;
        try { addOrUpdateMoodleByPlayer.InvokeAction(statusId, player); return true; }
        catch (Exception ex) { Plugin.Log.Error(ex, "Failed to apply a Moodles status."); return false; }
    }

    /// Never falls back to ClearStatus - removing just this one status is the point.
    public bool RemoveStatus(Guid statusId)
    {
        var player = Player.Object;
        if (player is null) return false;
        try { removeMoodleByPlayer.InvokeAction(statusId, player); return true; }
        catch (Exception ex) { Plugin.Log.Error(ex, "Failed to remove a single Moodles status (Moodles may be too old to expose RemoveMoodleByPlayerV2)."); return false; }
    }

    public bool ClearStatus()
    {
        var player = Player.Object;
        if (player is null) return false;
        try { clearStatusManagerByPlayer.InvokeAction(player); return true; }
        catch (Exception ex) { Plugin.Log.Error(ex, "Failed to clear the Sub's Moodles status."); return false; }
    }
}
