using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Relay;
using Oathbound.Plugin.Rulebook;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

public sealed partial class ModuleWindow
{
    /// Which part of a rule's editor to draw: the wizard shows details and outcomes as separate steps.
    private enum EditorPart { All, Details, Outcomes }

    private void DrawTimeEditor(TimeRule rule, EditorPart part = EditorPart.All)
    {
        ImGui.PushID(rule.Id);
        var changed = false;
        if (part != EditorPart.Outcomes)
        {
            if (DrawName(rule.Name, out var name)) { rule.Name = name; changed = true; }
            var trigger = (int)rule.Trigger;
            ItemWidth(200);
            if (ImGui.Combo("##trigger", ref trigger, TimeTriggerNames, TimeTriggerNames.Length)) { rule.Trigger = (TimeTrigger)trigger; changed = true; }
            if (rule.Trigger == TimeTrigger.AtTime)
            {
                changed |= DrawClock("时间", rule.Minutes, v => rule.Minutes = v);
                IconGlyph.HelpMarker($"按服从者当地时间执行。若当时未登录，在 {RulebookLimits.TimeRuleWindowMinutes} 分钟内登录仍会执行，超时则当天跳过。");
                var first = true;
                foreach (var (day, label) in WeekdayChoices)
                {
                    var width = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(label).X;
                    if (!first)
                        ContinueRowOrWrap(width);
                    first = false;
                    var on = TimeRules.On(rule.Weekdays, day);
                    if (ImGui.Checkbox($"{label}##day{(int)day}", ref on))
                    {
                        rule.Weekdays = on ? rule.Weekdays | (1 << (int)day) : rule.Weekdays & ~(1 << (int)day);
                        changed = true;
                    }
                }
            }
        }
        if (part != EditorPart.Details)
        {
            Section.SubHeading("执行");
            changed |= DrawConsequenceEditor("does", rule.Consequence);
            ImGui.Spacing();
            var cd = rule.CooldownSeconds;
            if (DrawCooldown("timeCooldown", ref cd, "此时间内不会重复执行。")) { rule.CooldownSeconds = cd; changed = true; }
        }
        if (changed) plugin.Configuration.Save();
        if (part == EditorPart.All)
            DrawDoneButton();
        ImGui.PopID();
    }

    private void DrawOathEditor(Oath oath, EditorPart part = EditorPart.All)
    {
        ImGui.PushID(oath.Id);
        var changed = false;
        if (part != EditorPart.Outcomes)
        {
            if (DrawName(oath.Name, out var name)) { oath.Name = name; changed = true; }

            // Drafts made before scopes were tied to duty oaths may hold a combination the editor can no longer show.
            if (!OathConditions.IsDuty(oath.Condition) && oath.Scope == OathScope.NextDuty)
            {
                oath.Scope = OathScope.ForATime;
                changed = true;
            }

            Section.SubHeading("对方承诺");
            changed |= DrawOathConditionPicker(oath);
            var condition = oath.Condition;
            if (OathConditions.TakesPhrase(condition))
            {
                var phrase = oath.Phrase;
                var (label, hint) = condition switch
                {
                    OathCondition.AddressOwner => ("必须使用的称呼", "例如 主人"),
                    OathCondition.ForbiddenWord => ("禁用词", "例如 不"),
                    OathCondition.AskBeforeLogoff => ("准许下线的用词", "例如 同意"),
                    _ => ("必须说的内容（可选）", "例如 早安"),
                };
                ItemWidth(200);
                if (ImGui.InputTextWithHint(label, hint, ref phrase, RulebookLimits.MaxPhraseLength)) { oath.Phrase = phrase; changed = true; }
                if (condition is OathCondition.AddressOwner or OathCondition.ForbiddenWord or OathCondition.MessageOwner or OathCondition.SayGoodnight)
                    IconGlyph.HelpMarker("不区分大小写，可出现在消息的任意位置。");
                else if (condition == OathCondition.AskBeforeLogoff)
                    IconGlyph.HelpMarker("准假名称。请在概览页点击「准许下线」，悄悄话不能授予许可。");
            }
            switch (condition)
            {
                case OathCondition.GreetOwner:
                {
                    var useAnimation = !string.IsNullOrEmpty(oath.AnimationId) || rbGreetAnimationMode == oath.Id;
                    if (ImGui.RadioButton("一个动作##greetVanilla", !useAnimation) && useAnimation)
                    {
                        oath.AnimationId = "";
                        oath.AnimationLabel = "";
                        rbGreetAnimationMode = null;
                        changed = true;
                    }
                    ImGui.SameLine();
                    if (ImGui.RadioButton("模组动画##greetModded", useAnimation) && !useAnimation)
                        rbGreetAnimationMode = oath.Id;

                    if (!useAnimation)
                    {
                        if (DrawEmoteCombo("动作##oathEmote", oath.EmoteId, ref rbEmoteSearch, out var picked)) { oath.EmoteId = picked.Id; changed = true; }
                        IconGlyph.HelpMarker("对方需在附近选中你并使用该动作。也可在誓约中点击「执行」，对你播放动作并保持下方时长，结束后才计入。");
                    }
                    else
                    {
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextUnformatted(string.IsNullOrEmpty(oath.AnimationLabel) ? "尚未选择动画。" : oath.AnimationLabel);
                        ImGui.SameLine();
                        if (ImGui.Button("选择动画"))
                        {
                            var target = oath;
                            plugin.AnimationPickerWindow.OpenImported(entry =>
                            {
                                target.AnimationId = entry.Id;
                                target.AnimationLabel = entry.DisplayLabel;
                                target.EmoteId = 0;
                                plugin.Configuration.Save();
                            });
                        }
                        IconGlyph.HelpMarker("来自服从者的动画库，请先同步目录。对方选中你并点击誓约中的「执行」后，插件会启用模组、播放动画并固定角色，保持指定时长后才计入。");
                    }

                    var hold = oath.HoldSeconds;
                    ItemWidth(100);
                    if (ImGui.InputInt("保持秒数##greetHold", ref hold, 5, 30)) { oath.HoldSeconds = Math.Clamp(hold, GestureCommand.MinHoldSeconds, GestureCommand.MaxHoldSeconds); changed = true; }
                    IconGlyph.HelpMarker("点击「执行」后固定角色的时长，到期后动画停止并恢复移动。紧急停止或你提前停止动画均不计入。");
                    break;
                }
                case OathCondition.DutyTimeLimit:
                    var limit = oath.TimeLimitMinutes;
                    ItemWidth(120);
                    if (ImGui.InputInt("每个副本限时（分钟）", ref limit, 5, 15)) { oath.TimeLimitMinutes = Math.Clamp(limit, 1, 600); changed = true; }
                    break;
                case OathCondition.StayInPlaces or OathCondition.AvoidPlaces:
                    changed |= DrawPlaceList("oathPlaces", oath.Places);
                    break;
                case OathCondition.Curfew:
                    changed |= DrawClock("开始", oath.CurfewStartMinutes, v => oath.CurfewStartMinutes = v);
                    changed |= DrawClock("结束", oath.CurfewEndMinutes, v => oath.CurfewEndMinutes = v);
                    IconGlyph.HelpMarker("按对方当地时间计算，此时段内任何时候在线均视为违约。");
                    break;
                case OathCondition.DutyQuota:
                    ImGui.TextUnformatted("适用副本");
                    IconGlyph.HelpMarker("留空表示任意副本。完成后才计入。");
                    changed |= DrawPlaceList("quotaDuties", oath.Places);
                    break;
                case OathCondition.JobLock:
                    changed |= DrawJobPicker(oath.JobIds);
                    break;
                case OathCondition.KeepItOn:
                {
                    var minutes = Math.Max(1, oath.GraceSeconds / 60);
                    ItemWidth(100);
                    if (ImGui.InputInt("穿回时限（分钟）##keepGrace", ref minutes, 1, 5))
                    {
                        oath.GraceSeconds = Math.Clamp(minutes * 60, RulebookLimits.MinKeepItOnGraceSeconds, RulebookLimits.MaxKeepItOnGraceSeconds);
                        changed = true;
                    }
                    IconGlyph.HelpMarker("以你或你的规则最后为对方设置的套装为准。束缚占用装备栏或你自己的命令不会被算作脱下。");
                    break;
                }
                case OathCondition.StayAtSide:
                {
                    var range = oath.RangeYalms;
                    ItemWidth(160);
                    if (ImGui.SliderFloat("范围（码）##sideRange", ref range, RulebookLimits.MinRangeYalms, RulebookLimits.MaxRangeYalms, "%.0f")) { oath.RangeYalms = range; changed = true; }
                    var grace = oath.GraceSeconds;
                    ItemWidth(100);
                    if (ImGui.InputInt("返回时限（秒）##sideGrace", ref grace, 5, 30))
                    {
                        oath.GraceSeconds = Math.Clamp(grace, RulebookLimits.MinSideGraceSeconds, RulebookLimits.MaxSideGraceSeconds);
                        changed = true;
                    }
                    var skip = oath.SkipInDuties;
                    if (ImGui.Checkbox("副本内不生效##sideSkip", ref skip)) { oath.SkipInDuties = skip; changed = true; }
                    IconGlyph.HelpMarker("仅在双方均已加载到同一区域时计算。你在其他区域时不会导致违约。");
                    break;
                }
                case OathCondition.AskBeforeLogoff:
                {
                    var window = oath.LeaveWindowMinutes;
                    ItemWidth(100);
                    if (ImGui.InputInt("下线许可时长（分钟）##leaveWindow", ref window, 5, 15))
                    {
                        oath.LeaveWindowMinutes = Math.Clamp(window, RulebookLimits.MinLeaveWindowMinutes, RulebookLimits.MaxLeaveWindowMinutes);
                        changed = true;
                    }
                    IconGlyph.HelpMarker("未获许可正常下线即违约。无法区分关闭游戏和崩溃，因此两者均不算违约。");
                    break;
                }
            }

            if (OathConditions.IsRitual(condition))
            {
                if (OathConditions.CountsTimes(condition))
                {
                    var times = oath.TimesPerPeriod;
                    ItemWidth(100);
                    if (ImGui.InputInt("次##ritualTimes", ref times, 1, 1)) { oath.TimesPerPeriod = Math.Clamp(times, 1, RulebookLimits.MaxTimesPerPeriod); changed = true; }
                    ImGui.SameLine();
                }
                ImGui.TextUnformatted("每");
                ImGui.SameLine();
                var every = oath.PeriodDays;
                ItemWidth(100);
                if (ImGui.InputInt("天##ritualEvery", ref every, 1, 1)) { oath.PeriodDays = Math.Clamp(every, 1, RulebookLimits.MaxPeriodDays); changed = true; }
                IconGlyph.HelpMarker("超过规定次数不额外计入。某个周期未完成不会立即结束誓约，但最终会判定违约。");
            }
            else if (oath.LedgerPerDone != 0 || oath.LedgerPerMissed != 0)
            {
                // Hidden amounts left over from a ritual condition would make the oath fail validation.
                oath.LedgerPerDone = 0;
                oath.LedgerPerMissed = 0;
                changed = true;
            }

            if (OathConditions.IsDuty(condition))
            {
                var scope = (int)oath.Scope;
                ItemWidth(260);
                if (ImGui.Combo("##scope", ref scope, OathScopeNames, OathScopeNames.Length)) { oath.Scope = (OathScope)scope; changed = true; }
            }
            if (oath.Scope == OathScope.ForATime)
                changed |= DrawOathDuration(oath);

        }
        if (part != EditorPart.Details)
        {
            Section.SubHeading("履约时");
            changed |= DrawLedgerDelta("keptLedger", oath.KeptLedger, v => oath.KeptLedger = v);
            changed |= DrawConsequenceEditor("kept", oath.Kept);
            Section.SubHeading("违约时");
            changed |= DrawLedgerDelta("brokenLedger", oath.BrokenLedger, v => oath.BrokenLedger = v);
            changed |= DrawConsequenceEditor("broken", oath.Broken);
            if (OathConditions.IsRitual(oath.Condition))
            {
                Section.SubHeading("每次");
                ImGui.TextUnformatted("已完成");
                ImGui.SameLine();
                changed |= DrawLedgerDelta("perDoneLedger", oath.LedgerPerDone, v => oath.LedgerPerDone = v);
                ImGui.TextUnformatted("未完成");
                ImGui.SameLine();
                changed |= DrawLedgerDelta("perMissedLedger", oath.LedgerPerMissed, v => oath.LedgerPerMissed = v);
                IconGlyph.HelpMarker("誓约期间每次达标时应用一次，周期结束时每个缺少的次数也分别应用一次。未完成时请设置负数。");
            }
            IconGlyph.WrappedDisabled("如需同时抽牌，请在牌组页的「自动抽牌」下勾选。");

            if (ShowAdvanced(oath.Strikes > 0 || oath.LedgerPerStrike != 0 || oath.StreakEvery > 0 || oath.Recurrence != OathRecurrence.Once))
                changed |= DrawOathRepeats(oath);
            if (oath.NeedsNewSub)
                Status.Line(StatusKind.Caution, "需要服从者使用当前或更高版本的 Oathbound，旧版会拒绝整本规则手册。");

        }
        if (part == EditorPart.All)
        {
            ImGui.Spacing();
            if (ImGui.Button("再次邀请"))
            {
                // A new id is a new offer; the old one keeps whatever state the Sub's client gave it.
                oath.Id = RuleIds.New();
                rbEditingId = oath.Id;
                changed = true;
            }
            IconGlyph.HelpMarker("履约、违约或拒绝后，下次发送时再次邀请对方接受同一誓约。");
        }
        if (changed) plugin.Configuration.Save();
        if (part == EditorPart.All)
            DrawDoneButton();
        ImGui.PopID();
    }

    private static string OathConditionLabel(OathCondition condition) =>
        OathChoices.SelectMany(g => g.Items).FirstOrDefault(i => i.Condition == condition).Label ?? condition.ToString();

    /// Grouped, so the D/s rituals come first and duty-only oaths are clearly separate.
    private static bool DrawOathConditionPicker(Oath oath)
    {
        var changed = false;
        ItemWidth(260);
        if (ImGui.BeginCombo("##condition", OathConditionLabel(oath.Condition)))
        {
            foreach (var (group, items) in OathChoices)
            {
                ImGui.TextColored(Theme.AccentHover, group);
                foreach (var (condition, label, help) in items)
                {
                    if (ImGui.Selectable($"  {label}", oath.Condition == condition))
                    {
                        oath.Condition = condition;
                        // Only duty oaths can be scoped to a duty; a ritual needs at least one full repeat to judge.
                        if (!OathConditions.IsDuty(condition))
                            oath.Scope = OathScope.ForATime;
                        if (OathConditions.IsRitual(condition) && oath.DurationMinutes < oath.PeriodDays * 1440)
                            oath.DurationMinutes = 7 * 1440;
                        switch (condition)
                        {
                            case OathCondition.KeepItOn:
                                oath.GraceSeconds = 5 * 60;
                                break;
                            case OathCondition.StayAtSide:
                                oath.GraceSeconds = 30;
                                break;
                            case OathCondition.AskBeforeLogoff when string.IsNullOrWhiteSpace(oath.Phrase):
                                oath.Phrase = "同意";
                                break;
                        }
                        changed = true;
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(help);
                }
            }
            ImGui.EndCombo();
        }
        var current = OathChoices.SelectMany(g => g.Items).FirstOrDefault(i => i.Condition == oath.Condition).Help;
        if (current is not null)
            IconGlyph.WrappedDisabled(current);
        return changed;
    }

    /// Rituals are counted in days; everything else in hours.
    private static bool DrawOathDuration(Oath oath)
    {
        ImGui.TextUnformatted("持续");
        ImGui.SameLine();
        ItemWidth(110);
        if (OathConditions.IsRitual(oath.Condition))
        {
            var days = Math.Max(1, oath.DurationMinutes / 1440);
            if (!ImGui.InputInt("天##oathDays", ref days, 1, 7))
                return false;
            oath.DurationMinutes = Math.Clamp(days, oath.PeriodDays, RulebookLimits.MaxOathMinutes / 1440) * 1440;
            return true;
        }
        var hours = Math.Max(1, oath.DurationMinutes / 60);
        var changed = ImGui.InputInt("小时##oathHours", ref hours, 1, 24);
        if (changed)
            oath.DurationMinutes = Math.Clamp(hours * 60, RulebookLimits.MinOathMinutes, RulebookLimits.MaxOathMinutes);
        ImGui.SameLine();
        ImGui.TextDisabled($"= {TimeText.Duration(TimeSpan.FromMinutes(oath.DurationMinutes))}");
        return changed;
    }

    /// A whole role toggles with its button; single jobs underneath.
    private static bool DrawJobPicker(List<uint> jobIds)
    {
        var changed = false;
        ImGui.TextUnformatted("允许的职业");
        IconGlyph.HelpMarker("基础职业也算作对应特职，例如幻术师可视为白魔法师。");
        foreach (var role in new[] { JobRole.Tank, JobRole.Healer, JobRole.Melee, JobRole.Ranged, JobRole.Caster })
        {
            ImGui.PushID((int)role);
            var members = Jobs.OfRole(role).ToList();
            var all = members.Count > 0 && members.All(jobIds.Contains);
            var label = Jobs.RoleName(role);
            if (ImGui.Checkbox(label, ref all))
            {
                jobIds.RemoveAll(members.Contains);
                if (all)
                    jobIds.AddRange(members);
                changed = true;
            }
            foreach (var job in Jobs.All.Where(j => j.Role == role))
            {
                var width = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(job.Abbreviation).X;
                ContinueRowOrWrap(width);
                var on = jobIds.Contains(job.Id);
                if (ImGui.Checkbox($"{job.Abbreviation}##job{job.Id}", ref on))
                {
                    if (on) jobIds.Add(job.Id);
                    else jobIds.Remove(job.Id);
                    changed = true;
                }
            }
            ImGui.PopID();
        }
        return changed;
    }

    /// Strikes, streak and recurrence. Values the current condition can't use are cleared, or validation would refuse them.
    private static bool DrawOathRepeats(Oath oath)
    {
        var changed = false;
        var canStrike = OathConditions.CanStrike(oath.Condition);
        if (!canStrike && (oath.Strikes != 0 || oath.LedgerPerStrike != 0))
        {
            oath.Strikes = 0;
            oath.LedgerPerStrike = 0;
            changed = true;
        }

        Section.SubHeading("宽限与重复");
        if (canStrike)
        {
            var strikes = oath.Strikes;
            ItemWidth(100);
            if (ImGui.InputInt("允许警告次数##strikes", ref strikes, 1, 1)) { oath.Strikes = Math.Clamp(strikes, 0, RulebookLimits.MaxStrikes); changed = true; }
            IconGlyph.HelpMarker("违约前允许的失误次数。设为 2 时前两次仅警告，第三次违约。设为 0 时首次失误即违约。");
            if (oath.Strikes > 0)
            {
                ImGui.TextUnformatted("每次警告");
                ImGui.SameLine();
                changed |= DrawLedgerDelta("perStrikeLedger", oath.LedgerPerStrike, v => oath.LedgerPerStrike = v);
            }
        }

        var recurrence = (int)oath.Recurrence;
        ItemWidth(200);
        if (ImGui.Combo("结束时##recurrence", ref recurrence, OathRecurrenceNames, OathRecurrenceNames.Length)) { oath.Recurrence = (OathRecurrence)recurrence; changed = true; }
        IconGlyph.HelpMarker("自动重新开始：对方在立誓时同意履约或违约后立即开始新一轮，也可停止续约。再次邀请：每轮都重新征求同意。");

        var canStreak = OathConditions.IsRitual(oath.Condition) || oath.Recurrence != OathRecurrence.Once;
        if (!canStreak && (oath.StreakEvery != 0 || oath.StreakLedger != 0 || oath.StreakDrawReward))
        {
            oath.StreakEvery = 0;
            oath.StreakLedger = 0;
            oath.StreakDrawReward = false;
            changed = true;
        }
        if (canStreak)
        {
            var every = oath.StreakEvery;
            ItemWidth(100);
            var unit = OathConditions.IsRitual(oath.Condition) ? $"连续完成的{OathText.Unit(oath)}数" : "连续履约轮数";
            if (ImGui.InputInt($"连续奖励间隔##streakEvery", ref every, 1, 1))
            {
                oath.StreakEvery = every <= 0 ? 0 : Math.Clamp(every, RulebookLimits.MinStreak, RulebookLimits.MaxStreak);
                changed = true;
            }
            ImGui.SameLine();
            ImGui.TextUnformatted(unit);
            IconGlyph.HelpMarker("连续次数达到此值及其倍数时发放奖励。漏做或违约时重新计数。设为 0 可关闭。");
            if (oath.StreakEvery > 0)
            {
                changed |= DrawLedgerDelta("streakLedger", oath.StreakLedger, v => oath.StreakLedger = v);
                var draw = oath.StreakDrawReward;
                if (ImGui.Checkbox("同时抽取奖励牌##streakDraw", ref draw)) { oath.StreakDrawReward = draw; changed = true; }
            }
        }
        return changed;
    }

    private void DrawPlaceEditor(PlaceRule rule, EditorPart part = EditorPart.All)
    {
        ImGui.PushID(rule.Id);
        var changed = false;
        if (part != EditorPart.Outcomes)
        {
            if (DrawName(rule.Name, out var name)) { rule.Name = name; changed = true; }
            Section.SubHeading("地点");
            changed |= DrawPlaceList("places", rule.Places);
        }
        if (part != EditorPart.Details)
        {
            Section.SubHeading("对方进入时");
            changed |= DrawConsequenceEditor("enter", rule.Enter);
            Section.SubHeading("对方离开时");
            changed |= DrawConsequenceEditor("leave", rule.Leave);
            ImGui.Spacing();
            var cd = rule.CooldownSeconds;
            if (DrawCooldown("placeCooldown", ref cd, "此时间内再次进入或离开不会触发。")) { rule.CooldownSeconds = cd; changed = true; }
        }
        if (changed) plugin.Configuration.Save();
        if (part == EditorPart.All)
            DrawDoneButton();
        ImGui.PopID();
    }

    private void DrawPresenceEditor(PresenceRule rule, EditorPart part = EditorPart.All)
    {
        ImGui.PushID(rule.Id);
        var changed = false;
        if (part != EditorPart.Outcomes)
        {
            if (DrawName(rule.Name, out var name)) { rule.Name = name; changed = true; }
            var range = rule.RangeYalms;
            ItemWidth(160);
            if (ImGui.SliderFloat("范围（码）", ref range, RulebookLimits.MinRangeYalms, RulebookLimits.MaxRangeYalms, "%.0f")) { rule.RangeYalms = range; changed = true; }
            IconGlyph.HelpMarker("进入范围半秒后视为到达。离开范围并再走出范围的四分之一（至少 1 码），持续一秒后视为离开。到达和离开在各自冷却期间只能触发一次。");
            var skipDuties = rule.SkipInDuties;
            if (ImGui.Checkbox("副本内不生效", ref skipDuties)) { rule.SkipInDuties = skipDuties; changed = true; }
            IconGlyph.HelpMarker("迷宫、讨伐战、团队任务等副本内不生效。副本结束后双方在附近视为到达。");
        }
        if (part != EditorPart.Details)
        {
            Section.SubHeading("你到达时");
            changed |= DrawConsequenceEditor("arrive", rule.Arrive);
            var leash = rule.LeashOnArrive;
            if (ImGui.Checkbox("让对方跟随你", ref leash)) { rule.LeashOnArrive = leash; changed = true; }
            IconGlyph.HelpMarker("需要对方授予跟随权限，跨区域跟随还需传送权限。对方客户端会通知你的客户端，使牵引绳随你移动。");
            if (rule.LeashOnArrive)
            {
                ImGui.SameLine();
                var length = rule.LeashLengthYalms;
                ItemWidth(110);
                if (ImGui.SliderInt("码##presenceLeash", ref length, LengthOption.MinYalms, LengthOption.MaxYalms)) { rule.LeashLengthYalms = length; changed = true; }
                ImGui.Indent();
                var pauseInDuties = rule.LeashPauseInDuties;
                if (ImGui.Checkbox("副本内暂停牵引##presenceLeash", ref pauseInDuties)) { rule.LeashPauseInDuties = pauseInDuties; changed = true; }
                IconGlyph.HelpMarker("服从者进入副本后暂时停止牵引，离开后恢复。需要服从者使用当前或更高版本的 Oathbound，旧版会保持牵引。");
                ImGui.Unindent();
            }
            changed |= DrawPresenceTell("arriveTell", rule.ArriveTell, v => rule.ArriveTell = v);
            Section.SubHeading("离开时");
            changed |= DrawConsequenceEditor("depart", rule.Depart);
            var unleash = rule.UnleashOnDepart;
            if (ImGui.Checkbox("解除牵引", ref unleash)) { rule.UnleashOnDepart = unleash; changed = true; }
            IconGlyph.HelpMarker("仅适用于你牵引的对象。牵引期间对方会跟随你，此项通常在你传送离开或牵引暂停时触发。");
            changed |= DrawPresenceTell("departTell", rule.DepartTell, v => rule.DepartTell = v);
            ImGui.Spacing();
            var cd = rule.CooldownSeconds;
            if (DrawCooldown("presenceCooldown", ref cd, "此时间内再次到达或离开不会触发。")) { rule.CooldownSeconds = cd; changed = true; }
        }
        if (changed) plugin.Configuration.Save();
        if (part == EditorPart.All)
            DrawDoneButton();
        ImGui.PopID();
    }

    private static bool DrawPresenceTell(string id, string value, Action<string> set)
    {
        ItemWidth(260);
        var changed = ImGui.InputTextWithHint($"对方向你发送##{id}", "可选，例如 我到了", ref value, RulebookLimits.MaxPresenceTellLength);
        if (changed)
            set(value);
        IconGlyph.HelpMarker("对方客户端通过 Oathbound 发送，显示为本地聊天中的 Oathbound 提示，不会发送到游戏聊天频道。");
        return changed;
    }

    private static bool DrawClock(string label, int minutes, Action<int> set)
    {
        var hours = minutes / 60;
        var mins = minutes % 60;
        var changed = false;
        ImGui.TextUnformatted(label);
        ImGui.SameLine();
        ItemWidth(90);
        if (ImGui.InputInt($"##h{label}", ref hours, 1, 3)) changed = true;
        ImGui.SameLine();
        ImGui.TextUnformatted(":");
        ImGui.SameLine();
        ItemWidth(90);
        if (ImGui.InputInt($"##m{label}", ref mins, 5, 15)) changed = true;
        if (changed)
            set(Math.Clamp(hours, 0, 23) * 60 + Math.Clamp(mins, 0, 59));
        return changed;
    }

    private bool DrawPlaceList(string id, List<PlaceRef> places)
    {
        var changed = false;
        ImGui.PushID(id);
        for (var i = 0; i < places.Count; i++)
        {
            ImGui.PushID(i);
            ImGui.BulletText(RulebookPlaces.Describe(places[i]));
            ContinueRowOrWrap(ButtonWidth("x"));
            if (ImGui.Button("x"))
            {
                places.RemoveAt(i);
                changed = true;
                ImGui.PopID();
                break;
            }
            ImGui.PopID();
        }

        if (ImGui.Button("+ 添加地点"))
            ImGui.OpenPopup("addPlace");
        // Popups auto-size to their widest item; a long saved label would otherwise stretch it across the screen.
        ImGui.SetNextWindowSizeConstraints(new Vector2(Scaled(320), 0), new Vector2(Scaled(320), float.MaxValue));
        if (ImGui.BeginPopup("addPlace"))
        {
            for (var kind = 1; kind < PlaceKindNames.Length; kind++)
                if (ImGui.Selectable(PlaceKindNames[kind]))
                {
                    places.Add(new PlaceRef { Kind = (PlaceKind)kind });
                    changed = true;
                }
            ImGui.Separator();
            var search = rbPlaceSearch.GetValueOrDefault(id, "");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##search", "查找指定地点", ref search, 60))
                rbPlaceSearch[id] = search;
            if (search.Trim().Length >= 2)
            {
                using (Section.List("placeResults", Scaled(200)))
                {
                    foreach (var (tid, tname) in TerritoryRows.Where(t => t.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)).Take(60))
                        if (ImGui.Selectable($"{tname}##t{tid}"))
                        {
                            places.Add(new PlaceRef { Kind = PlaceKind.Territory, TerritoryId = tid, Name = tname });
                            changed = true;
                            ImGui.CloseCurrentPopup();
                        }
                }
            }
            else
            {
                ImGui.TextDisabled("请至少输入 2 个字符。");
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
        return changed;
    }

    // ---- Consequences ----
}
