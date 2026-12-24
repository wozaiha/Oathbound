using System;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Ipc;
using Oathbound.Plugin.Relay;

namespace Oathbound.Plugin.Safety;

/// The safeword: reverts every local restriction/effect except a locked collar. Never ends a pairing.
/// Each step is isolated so one failure never stops the rest.
public sealed class PanicHandler
{
    private readonly PairingService pairing;
    private readonly GlamourerIpc glamourer;
    private readonly SlotLockManager slotLocks;
    private readonly HonorificIpc honorific;
    private readonly MovementLockService movementLock;
    private readonly RestrictionRuleManager restrictionRules;
    private readonly RestraintCommand restraints;
    private readonly ToyControlCommand toyControl;
    private readonly SubRuntimeState runtimeState;
    private readonly FollowCommand follow;
    private readonly HotbarBlockVisuals hotbarVisuals;
    private readonly AttachedMoodleLedger moodleLedger;
    private readonly GestureCommand gesture;
    private readonly ReactionService reactions;
    private readonly TeleportCommand teleport;
    private readonly CageService cage;

    public PanicHandler(PairingService pairing, GlamourerIpc glamourer, SlotLockManager slotLocks, HonorificIpc honorific, MovementLockService movementLock, RestrictionRuleManager restrictionRules, RestraintCommand restraints, ToyControlCommand toyControl, SubRuntimeState runtimeState, FollowCommand follow, HotbarBlockVisuals hotbarVisuals, AttachedMoodleLedger moodleLedger, GestureCommand gesture, ReactionService reactions, TeleportCommand teleport, CageService cage)
    {
        this.cage = cage;
        this.hotbarVisuals = hotbarVisuals;
        this.moodleLedger = moodleLedger;
        this.gesture = gesture;
        this.reactions = reactions;
        this.teleport = teleport;
        this.pairing = pairing;
        this.glamourer = glamourer;
        this.slotLocks = slotLocks;
        this.honorific = honorific;
        this.movementLock = movementLock;
        this.restrictionRules = restrictionRules;
        this.restraints = restraints;
        this.toyControl = toyControl;
        this.runtimeState = runtimeState;
        this.follow = follow;
    }

    /// Extra resets that must run with every local revert.
    public Action? AfterLocalRevert { get; set; }

    /// Panic only, not unpair: suspends rulebooks on every pairing.
    public Action? OnPanic { get; set; }

    /// Set once by Plugin.
    public Games.GamesService? Games { get; set; }

    /// Panic only, not unpair: tells the Sub's Owners. Last, so it never holds up a revert.
    public Action? NotifyOwners { get; set; }

    public void Panic()
    {
        // First, so nothing the cage drives keeps moving the Sub once the movement lock is released.
        RunStep("打开笼子", cage.ReleaseAllForPanic);
        RunStep("结束游戏", () => Games?.EndForPanic());
        RevertLocalState(LeashEnd.Panic);
        if (OnPanic is { } onPanic)
            RunStep("暂停规则手册", onPanic);
        if (NotifyOwners is { } notify)
            RunStep("通知主人", notify);
        Plugin.Log.Information("Panic triggered: outfit reverted, title cleared, leash and movement lock released, all slot locks except the collar's and all restriction rules released. Every pairing and the collar remain.");
    }

    /// Ends one pairing and reverts local state like panic, since applied state can't be attributed to a pairing.
    public void ReleasePairing(PairingState target)
    {
        RunStep("unpair", () => pairing.ReleasePeer(target));
        if (cage.Cage?.PairingId == target.Id)
            RunStep("打开笼子", () => cage.Open("设置笼子的配对已结束"));
        RevertLocalState(follow.LeashedPairingId == target.Id ? LeashEnd.PairingEnded : LeashEnd.Other);
    }

    private void RevertLocalState(LeashEnd leashReason)
    {
        if (AfterLocalRevert is { } after)
            RunStep("清除自定义触发器效果记录", after);
        // First, so a leash journey it stops isn't reported as a travel failure.
        RunStep("解除牵引", () => follow.Release(leashReason));
        // The collar's lock is kept, so enforcement puts the collar piece back after this revert.
        RunStep("还原套装", () => glamourer.RevertToAutomationFull());
        RunStep("解除项圈以外的装备栏锁定", () => slotLocks.ReleaseAllForPanic(keepOwner: CollarCommand.Owner));
        RunStep("清除项圈以外的所有状态效果", () => moodleLedger.ClearAllExceptCollar());

        RunStep("清除称号", () =>
        {
            if (runtimeState.TitleApplied)
                honorific.ClearTitle();
        });

        // Before the lock release, or vnavmesh would keep walking the Sub with nothing holding them.
        RunStep("停止传送", () => teleport.Stop("panic"));
        RunStep("解除移动锁定", movementLock.ReleaseAll);
        // Another pairing's cage survives an unpair; it takes its claims again next frame.
        RunStep("恢复笼子限制", cage.ForgetClaims);
        RunStep("解除限制规则", restrictionRules.ReleaseAllForPanic);
        // Repeated directly so a failed rule release can never leave the hotbars greyed out.
        RunStep("恢复快捷栏", hotbarVisuals.Hide);
        RunStep("解除束缚并清除保存的束缚记录", restraints.ReleaseAllForPanic);
        // Oathbound locks the mods it holds, so only panic can turn them off.
        RunStep("停止动作动画", gesture.ResetActiveTemporary);
        RunStep("停止玩具控制", toyControl.ReleaseAllForPanic);
        RunStep("暂停玩具触发器", () => runtimeState.ToyTriggersSuspended = true);
        RunStep("暂停反应并关闭反应模组", reactions.ReleaseAllForPanic);

        runtimeState.Reset();
    }

    private static void RunStep(string name, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, $"Panic step '{name}' failed - continuing with remaining steps.");
        }
    }
}
