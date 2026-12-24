using System;
using System.Linq;
using Dalamud.Interface.ImGuiNotification;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;

namespace Oathbound.Plugin.Rulebook;

/// The escalation ladder. Every move is a `ladder up|down` consequence through the queue, so the combat hold applies;
/// when it runs, the old stage's restraint comes off and the new one goes on through the normal restraint dispatch.
/// The stage number outlives panic and the permission going off; its restraint is put back once the rulebook runs again.
public sealed partial class RulebookService
{
    private RestraintCommand? restraints;

    /// Set once by Plugin.
    public void AttachRestraints(RestraintCommand restraintCommand)
    {
        restraints = restraintCommand;
        restraintCommand.StruggleFailed += OnStruggleFailed;
        restraintCommand.LadderStruggled += OnLadderStruggled;
    }

    public void DetachRestraints()
    {
        if (restraints is null)
            return;
        restraints.StruggleFailed -= OnStruggleFailed;
        restraints.LadderStruggled -= OnLadderStruggled;
        restraints = null;
    }

    public static string LadderStageName(Ladder ladder, int stage) =>
        stage <= 0 ? "自由" : stage <= ladder.Stages.Count && ladder.Stages[stage - 1].Name is { Length: > 0 } name ? name : $"第 {stage} 级";

    /// `ladder up`, `ladder down`, or the Owner's own `ladder set <n>`.
    public LocalTestResult Ladder(string rest, PairingState? sourcePairing)
    {
        if (sourcePairing is null || !IsRunning(sourcePairing) || sourcePairing.Rulebook.Accepted?.Ladder is not { Stages.Count: > 0 } ladder)
            return LocalTestResult.Fail("此配对没有正在运行且包含阶梯的规则手册。");
        if (!LadderCommand.TryParse(rest, allowSet: true, out var delta, out var setTo))
            return LocalTestResult.Fail("请使用「ladder up」、「ladder down」或「ladder set <n>」。");
        var state = sourcePairing.Rulebook.Ladder;
        return MoveLadder(sourcePairing, ladder, setTo ?? state.Stage + delta);
    }

    private LocalTestResult MoveLadder(PairingState pairing, Ladder ladder, int target)
    {
        var state = pairing.Rulebook.Ladder;
        var to = Math.Clamp(target, 0, ladder.Stages.Count);
        if (to == state.Stage)
        {
            var why = to == 0 ? "已完全解除" : to == ladder.Stages.Count ? "已达最高级" : "已处于该等级";
            Log(pairing, RulebookEventKind.ConsequenceSkipped, Rulebook.Ladder.RuleId, $"阶梯：{why}（第 {to} 级）。");
            return LocalTestResult.Ok($"阶梯{why}。");
        }

        ReleaseLadderRestraint(state);
        var up = to > state.Stage;
        state.Stage = to;
        state.Released = false;
        if (up)
            state.DecaySeconds = 0;
        var name = LadderStageName(ladder, to);
        Log(pairing, RulebookEventKind.ConsequenceRan, Rulebook.Ladder.RuleId,
            to == 0 ? "阶梯已完全放宽，所有阶梯束缚均已解除。" : $"阶梯已{(up ? "收紧" : "放宽")}至第 {to} 级「{name}」。");
        Notify(up ? "阶梯已收紧" : "阶梯已放宽", to == 0 ? "你已脱离阶梯。" : $"第 {to} / {ladder.Stages.Count} 级：{name}。",
            up ? NotificationType.Warning : NotificationType.Success);
        if (to > 0)
            ApplyLadderStage(pairing, ladder);
        config.SaveNow();
        return LocalTestResult.Ok(to == 0 ? "阶梯已完全放宽。" : $"阶梯处于第 {to} 级「{name}」。");
    }

    /// Puts the current stage's restraint on through the normal dispatch, so the Restraints permission still decides.
    /// A refusal leaves the stage off until the ladder next moves rather than retrying every second.
    private void ApplyLadderStage(PairingState pairing, Ladder ladder)
    {
        var state = pairing.Rulebook.Ladder;
        if (restraints is null || state.Stage <= 0 || state.Stage > ladder.Stages.Count)
            return;
        var stage = ladder.Stages[state.Stage - 1];
        var command = RestraintStruggle.Insert(stage.Command, new StruggleSetting(stage.Struggle, 0));
        restraints.LastLockedRuntimeId = null;
        var result = listener.RunRulebookCommand(command, pairing);
        var worn = restraints.LastLockedRuntimeId is { } id ? config.WornRestraints.FirstOrDefault(w => w.RuntimeId == id) : null;
        if (!result.Success || worn?.Lock is not { } wornLock)
        {
            state.Released = true;
            Log(pairing, RulebookEventKind.ConsequenceSkipped, Rulebook.Ladder.RuleId, $"阶梯第 {state.Stage} 级：已跳过「{ConsequenceText.Describe(stage.Command)}」，{result.Message}");
            return;
        }
        wornLock.Ladder = true;
        wornLock.StruggleNextTryUtc = state.StruggleNextTryUtc is { } next && next > DateTime.UtcNow ? next : null;
        state.RuntimeId = worn.RuntimeId;
        config.Save();
    }

    private void ReleaseLadderRestraint(LadderState state)
    {
        if (state.RuntimeId is { } id)
            restraints?.ReleaseLadderStage(id);
        state.RuntimeId = null;
    }

    /// Every second for every Sub pairing, running or not.
    private void TickLadder(PairingState pairing)
    {
        var state = pairing.Rulebook.Ladder;
        if (pairing.Rulebook.Accepted?.Ladder is not { Stages.Count: > 0 } ladder)
        {
            if (state.Stage != 0 || state.RuntimeId is not null)
                ResetLadder(pairing);
            return;
        }
        var now = Now();
        var worn = state.RuntimeId is { } id ? config.WornRestraints.FirstOrDefault(w => w.RuntimeId == id) : null;

        if (!IsRunning(pairing))
        {
            // Panic, a pause or the permission off: the restraint comes off, the stage stays for when it runs again.
            if (state.RuntimeId is not null)
            {
                ReleaseLadderRestraint(state);
                config.Save();
            }
            state.DecayCheckedUnixSeconds = now;
            return;
        }

        if (state.RuntimeId is not null && worn is null)
        {
            state.RuntimeId = null;
            state.Released = true;
            Log(pairing, RulebookEventKind.ConsequenceSkipped, Rulebook.Ladder.RuleId, $"第 {state.Stage} 级的束缚被外部操作解除，下次调整阶梯前不会重新施加。");
        }

        if (state.Stage > 0 && state.RuntimeId is null && !state.Released
            && !RulebookGameEvents.ShouldHoldConsequences() && RestraintCommand.CanChangeCharacter())
        {
            ApplyLadderStage(pairing, ladder);
            config.Save();
        }

        TickLadderDecay(pairing, ladder, now);
    }

    private void TickLadderDecay(PairingState pairing, Ladder ladder, long now)
    {
        var state = pairing.Rulebook.Ladder;
        var since = state.DecayCheckedUnixSeconds;
        state.DecayCheckedUnixSeconds = now;
        if (ladder.DecayHours <= 0 || state.Stage <= 0)
        {
            state.DecaySeconds = 0;
            return;
        }
        if (since > 0 && now > since)
            state.DecaySeconds += now - since;
        var period = ladder.DecayHours * 3600L;
        if (state.DecaySeconds < period)
            return;
        // A long absence catches up all at once, never past free.
        var steps = (int)Math.Min(state.DecaySeconds / period, state.Stage);
        state.DecaySeconds = 0;
        Log(pairing, RulebookEventKind.ConsequenceRan, Rulebook.Ladder.RuleId, $"阶梯衰减：期间没有收紧，已放宽 {steps} 级。");
        Fire(pairing, Rulebook.Ladder.RuleId, "阶梯衰减", Enumerable.Repeat(LadderCommand.DownCommand, steps).ToList(), null, 0);
        config.Save();
    }

    /// Ladder seconds the Sub has left until decay loosens a stage, or null without decay.
    public TimeSpan? LadderDecayLeft(PairingState pairing) =>
        pairing.Rulebook.Accepted?.Ladder is { DecayHours: > 0 } ladder && pairing.Rulebook.Ladder.Stage > 0
            ? TimeSpan.FromSeconds(Math.Max(0, ladder.DecayHours * 3600L - pairing.Rulebook.Ladder.DecaySeconds))
            : null;

    private void ResetLadder(PairingState pairing)
    {
        var state = pairing.Rulebook.Ladder;
        ReleaseLadderRestraint(state);
        pairing.Rulebook.Ladder = new LadderState();
    }

    /// A stage whose restraint changed in the new version comes off, and the tick puts the new one on.
    private void ReconcileLadder(PairingState pairing, RulebookDocument? previous, RulebookDocument doc)
    {
        var state = pairing.Rulebook.Ladder;
        if (doc.Ladder is not { Stages.Count: > 0 } ladder)
        {
            ResetLadder(pairing);
            return;
        }
        var stage = Math.Min(state.Stage, ladder.Stages.Count);
        var before = previous?.Ladder is { } old && state.Stage > 0 && state.Stage <= old.Stages.Count ? old.Stages[state.Stage - 1] : null;
        var after = stage > 0 ? ladder.Stages[stage - 1] : null;
        if (stage != state.Stage || before?.Command != after?.Command || before?.Struggle != after?.Struggle)
        {
            ReleaseLadderRestraint(state);
            state.Released = false;
        }
        state.Stage = stage;
    }

    private PairingState? LadderPairing(Guid? pairingId) =>
        pairingId is { } id && config.FindPairingById(id) is { IsPaired: true, Direction: PairingDirection.SubSide } pairing
        && IsRunning(pairing) && pairing.Rulebook.Accepted?.Ladder is { Stages.Count: > 0 }
            ? pairing
            : null;

    private void OnStruggleFailed(Guid? pairingId)
    {
        if (LadderPairing(pairingId) is not { } pairing || pairing.Rulebook.Accepted!.Ladder!.FailedStruggles is not (> 0 and var every))
            return;
        var state = pairing.Rulebook.Ladder;
        state.FailedStruggles++;
        if (state.FailedStruggles < every)
        {
            config.Save();
            return;
        }
        state.FailedStruggles = 0;
        Log(pairing, RulebookEventKind.ConsequenceRan, Rulebook.Ladder.RuleId, every == 1 ? "挣扎失败，阶梯收紧。" : $"已累计 {every} 次挣扎失败，阶梯收紧。");
        Fire(pairing, Rulebook.Ladder.RuleId, "阶梯（挣扎失败）", [LadderCommand.UpCommand], null, 0);
    }

    private void OnLadderStruggled(Guid? pairingId, bool escaped, DateTime nextTry)
    {
        if (LadderPairing(pairingId) is not { } pairing)
            return;
        pairing.Rulebook.Ladder.StruggleNextTryUtc = nextTry;
        Log(pairing, RulebookEventKind.ConsequenceRan, Rulebook.Ladder.RuleId, escaped ? "成功挣脱本级束缚，阶梯放宽。" : "未能挣脱本级束缚，阶梯收紧。");
        Fire(pairing, Rulebook.Ladder.RuleId, escaped ? "阶梯（挣脱）" : "阶梯（挣扎失败）", [escaped ? LadderCommand.DownCommand : LadderCommand.UpCommand], null, 0);
    }
}
