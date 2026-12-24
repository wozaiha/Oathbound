using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Relay;

namespace Oathbound.Plugin.UI;

/// collar/looking-for-pair: a profile, browsing, private likes, matches and blocks. Nothing here sends a command; a
/// match only opens a chat.
public sealed partial class ModuleWindow
{
    private const string LfpRules =
        "寻找伙伴仅限年满 18 周岁的成年人使用。\n" +
        "- 真诚友善，禁止骚扰、仇恨言论和威胁。\n" +
        "- 请勿在资料中填写角色名、服务器或任何现实身份信息。\n" +
        "- 图片不得包含色情内容。\n" +
        "- 尊重双方意愿。匹配只是开始交流，不代表任何承诺。\n" +
        "- 遇到让你不适的人请直接屏蔽，对方将无法再看到你。";

    private LfpProfileFields? lfpDraft;
    private string lfpDraftVisibility = "public";
    private bool lfpDraftHidden;
    private bool lfpAdultChecked;
    private bool lfpRulesChecked;
    private string lfpCodeInput = "";
    private string? lfpTab;
    private float? lfpProfileContentHeight;
    /// The profile shown full size in the viewer, and what it was opened from (its actions depend on that).
    private (LfpProfileFields Fields, string? Picture, LfpProfileWire? Profile, LfpMatchState? Match, string Context)? lfpViewing;
    private bool lfpViewerOpening;

    /// protocol/constants.json allows 1000; a card shows this much and the viewer the rest.
    private const int LfpBioPreviewChars = 160;
    private const int LfpBioPreviewLines = 3;

    private LookingForPairService Lfp => plugin.LookingForPair;

    private void DrawLookingForPairModule()
    {
        var state = plugin.Configuration.LookingForPair;
        if (!Lfp.Attested)
        {
            DrawLfpGate();
            if (state.Matches.Count > 0)
                using (Section.Begin("lfpMatchesOnly", "你的匹配"))
                    DrawLfpMatches(state);
            return;
        }

        if (Lfp.LastError is { } error) Status.Line(StatusKind.Error, error);
        else if (Lfp.LastNotice is { } notice) Status.Line(StatusKind.Ok, notice);

        // Not inside a Section: those size to their content, which would collapse the Profile tab's fill-the-window layout.
        if (!ImGui.BeginTabBar("lfpTabBar")) return;
        LfpTab("个人资料", "profile", () => DrawLfpProfile(state));
        LfpTab("浏览", "browse", DrawLfpBrowse);
        var unseen = Lfp.UnseenMatches;
        LfpTab(unseen > 0 ? $"匹配（{unseen} 条新匹配）###lfpMatches" : "匹配###lfpMatches", "matches", () => DrawLfpMatches(state));
        LfpTab("已喜欢", "liked", DrawLfpLiked);
        LfpTab("已屏蔽", "blocked", DrawLfpBlocked);
        ImGui.EndTabBar();
        DrawLfpViewer();
    }

    private void LfpTab(string label, string id, Action draw)
    {
        var open = ImGui.BeginTabItem(label);
        // The tour's "lfpTabs" step points at the tab row; the first tab stands in for it.
        if (id == "profile") TutorialService.Anchor(TutorialAnchors.Section("lfpTabs"));
        if (!open) return;
        if (lfpTab != id)
        {
            lfpTab = id;
            Lfp.DismissMessages();
            if (id == "browse" && !Lfp.BrowseLoaded) Lfp.LoadBrowse();
            if (id == "liked") Lfp.LoadLikes();
            if (id == "blocked") Lfp.LoadBlocks();
        }
        draw();
        ImGui.EndTabItem();
    }

    // ---- gate --------------------------------------------------------------------------------------------------------

    private void DrawLfpGate()
    {
        using var section = Section.Begin("lfpGate", "开始之前");
        IconGlyph.WrappedDisabled("创建个人资料供他人查看，也可以浏览他人的资料并点赞。互相喜欢即可匹配并聊天。只有你主动分享后，对方才能看到角色信息。");
        ImGui.Spacing();
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
            ImGui.TextWrapped(LfpRules);
        ImGui.Spacing();
        Layout.WrappedCheckbox("我已年满 18 周岁##lfpAdult", ref lfpAdultChecked);
        Layout.WrappedCheckbox("我接受以上社区规则##lfpRules", ref lfpRulesChecked);
        using (ImRaii.Disabled(!lfpAdultChecked || !lfpRulesChecked))
        {
            if (ImGui.Button("继续##lfpAttest"))
                Lfp.Attest();
        }
        IconGlyph.HelpMarker("此确认保存在本机。可在「个人资料」页撤回，撤回时会删除你的资料。");
    }

    // ---- profile -----------------------------------------------------------------------------------------------------

    private void DrawLfpProfile(LookingForPairState state)
    {
        if (lfpDraft is null)
        {
            lfpDraft = state.Fields.Clone();
            lfpDraftVisibility = state.Visibility;
            lfpDraftHidden = state.Hidden;
        }
        var draft = lfpDraft;

        // The save bar sits right under the form, and only sticks to the bottom edge when the window is too short to
        // show everything: the scroll area is as tall as last frame's content, capped at the room above the bar.
        var footer = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y * 3 + Layout.Scaled(2f);
        var room = ImGui.GetContentRegionAvail().Y - footer;
        var height = lfpProfileContentHeight is { } measured ? Math.Min(measured, room) : room;
        using (var scroll = ImRaii.Child("lfpProfileScroll", new Vector2(0, Math.Max(height, Layout.Scaled(60f)))))
        {
            if (scroll)
            {
                DrawLfpProfileStatus(state);
                TwoColumns("lfpProfileColumns", () => DrawLfpPictureColumn(state, draft), () => DrawLfpForm(draft));
                DrawLfpProfileMore(state);
                lfpProfileContentHeight = ImGui.GetCursorPosY();
            }
        }
        DrawLfpSaveBar(state, draft);
    }

    private void DrawLfpProfileStatus(LookingForPairState state)
    {
        if (!state.Published)
        {
            Status.Line(StatusKind.Info, "尚未创建个人资料。请填写后点击底部的「创建资料」。");
            return;
        }
        var listed = Lfp.OwnProfile?.Listed ?? true;
        var where = state.Hidden ? "已隐藏，所有人均不可见。" : !listed ? "已连续 60 天未刷新，不再展示。" : state.Visibility == "public" ? "公开，可在浏览页看到。" : "私密，仅持有资料码的人可见。";
        Status.Line(state.Hidden || !listed ? StatusKind.Caution : StatusKind.Ok, where);
        if (state.ProfileCode is not { } code) return;
        var formatted = code.Length == 10 ? $"{code[..5]}-{code[5..]}" : code;
        ImGui.TextUnformatted("你的资料码：");
        ImGui.SameLine();
        ImGui.TextColored(Theme.Accent, formatted);
        ImGui.SameLine();
        if (ImGui.SmallButton("复制##lfpCode")) ImGui.SetClipboardText(formatted);
        ImGui.SameLine();
        using (ImRaii.Disabled(Lfp.Busy))
            if (ImGui.SmallButton("生成新码##lfpNewCode")) Lfp.NewCode();
        IconGlyph.HelpMarker("持有此码的人即使在私密模式下也能查看你的资料并点赞。生成新码后旧码失效。");
    }

    /// The picture with its buttons, then the card as others see it (the saved version).
    private void DrawLfpPictureColumn(LookingForPairState state, LfpProfileFields draft)
    {
        using (Section.Begin("lfpPicture", "头像"))
        {
            var size = Layout.Scaled(120f);
            if (Lfp.OwnPicturePath is { } path) LfpImage(path, size);
            else LfpPlaceholder(draft.DisplayName.Length > 0 ? draft.DisplayName : "?", size);
            using (ImRaii.Disabled(Lfp.Busy))
            {
                if (ImGui.Button(Lfp.OwnPicturePath is null ? "上传图片…##lfpPic" : "更改…##lfpPic"))
                    plugin.FileDialogManager.OpenFileDialog("头像", "Pictures{.png,.jpg,.jpeg}", (ok, picked) =>
                    {
                        if (ok) Lfp.SetPicture(picked);
                    });
                if (Lfp.OwnPicturePath is not null)
                {
                    ImGui.SameLine();
                    if (ImGui.Button("移除##lfpPicRemove")) Lfp.RemovePicture();
                }
            }
            IconGlyph.WrappedDisabled(!state.Published && Lfp.OwnPicturePath is not null
                ? "将在创建资料时上传。"
                : "可选，图片将缩小至 512 像素。能查看资料的人都能看到头像。不得包含角色名或色情内容。");
        }

        if (!state.Published) return;
        using (Section.Begin("lfpPreview", "他人看到的资料"))
        {
            var size = Layout.Scaled(56f);
            if (Lfp.OwnProfile?.Picture is not null && Lfp.OwnPicturePath is { } own) LfpImage(own, size);
            else LfpPlaceholder(state.Fields.DisplayName, size);
            ImGui.SameLine();
            ImGui.BeginGroup();
            DrawLfpSummaryText(state.Fields, null);
            ImGui.EndGroup();
            if (state.Fields.Bio.Length > 0) ImGui.TextWrapped(state.Fields.Bio);
        }
    }

    private void DrawLfpForm(LfpProfileFields draft)
    {
        using var section = Section.Begin("lfpProfileEditor", "你的个人资料");
        IconGlyph.WrappedDisabled("请勿填写角色名或服务器。匹配后可在聊天中分享。");

        if (ImGui.BeginTable("lfpFields", 2, ImGuiTableFlags.SizingStretchSame))
        {
            LfpCell("显示名称", () =>
            {
                var name = draft.DisplayName;
                if (ImGui.InputTextWithHint("##lfpName", "2 至 32 个字符", ref name, 128)) draft.DisplayName = name;
            });
            LfpCell("称谓（可选）", () =>
            {
                var pronouns = draft.Pronouns ?? "";
                if (ImGui.InputTextWithHint("##lfpPronouns", "she/her", ref pronouns, 96)) draft.Pronouns = pronouns;
            });
            LfpCell("种族", () => draft.Race = LfpPick("##lfpRace", LookingForPairService.Races, LookingForPairService.RaceNames, draft.Race, null)!);
            LfpCell("性别", () => draft.Gender = LfpPick("##lfpGender", LookingForPairService.Genders, LookingForPairService.GenderNames, draft.Gender, null)!);
            LfpCell("我的身份", () => draft.Role = LfpPick("##lfpRole", LookingForPairService.Roles, LookingForPairService.RoleNames, draft.Role, null)!);
            LfpCell("想寻找", () => draft.Seeking = LfpPick("##lfpSeeking", LookingForPairService.Seeking, LookingForPairService.SeekingNames, draft.Seeking, null)!);
            LfpCell("数据中心", () => draft.DataCenter = LfpPick("##lfpDc", LookingForPairService.DataCenters, LookingForPairService.DataCenterNames, draft.DataCenter, "不限 / 不透露"));
            ImGui.EndTable();
        }

        var bio = draft.Bio;
        var bioChars = bio.Trim().EnumerateRunes().Count();
        ImGui.TextColored(Theme.TextMuted, "简介");
        ImGui.SameLine();
        ImGui.TextColored(bioChars > 1000 ? Theme.Error : Theme.TextMuted, $"({bioChars}/1000)");
        if (ImGui.InputTextMultiline("##lfpBio", ref bio, 4000, new Vector2(-1, Layout.Scaled(84f)))) draft.Bio = bio;

        ImGui.TextColored(Theme.TextMuted, "可见范围");
        if (ImGui.RadioButton("公开##lfpVis", lfpDraftVisibility == "public")) lfpDraftVisibility = "public";
        ImGui.SameLine();
        if (ImGui.RadioButton("私密（仅凭资料码）##lfpVis", lfpDraftVisibility == "private")) lfpDraftVisibility = "private";
        IconGlyph.HelpMarker("公开资料会出现在浏览页，私密资料仅对持有资料码的人可见。");
        Layout.WrappedCheckbox("暂时隐藏我的资料##lfpHidden", ref lfpDraftHidden);
    }

    /// One labelled field in the two-column form table, the label above it.
    private static void LfpCell(string label, Action field)
    {
        ImGui.TableNextColumn();
        ImGui.TextColored(Theme.TextMuted, label);
        ImGui.SetNextItemWidth(-1);
        field();
    }

    private static string? LfpPick(string id, string[] ids, string[] names, string? current, string? noneLabel)
    {
        var preview = current is null ? noneLabel ?? "" : LookingForPairService.NameOf(ids, names, current);
        if (!ImGui.BeginCombo(id, preview)) return current;
        var picked = current;
        if (noneLabel is not null && ImGui.Selectable(noneLabel, current is null)) picked = null;
        for (var i = 0; i < ids.Length; i++)
            if (ImGui.Selectable(names[i], ids[i] == current)) picked = ids[i];
        ImGui.EndCombo();
        return picked;
    }

    /// Create or Save, always visible, with whatever stops it or whether there's anything to save.
    private void DrawLfpSaveBar(LookingForPairState state, LfpProfileFields draft)
    {
        ImGui.Separator();
        var problem = LookingForPairService.Validate(draft);
        var dirty = !state.Published || LfpChanged(state, draft);
        using (ImRaii.Disabled(Lfp.Busy || problem is not null || !dirty))
        using (Theme.PushPrimaryButton())
        {
            if (ImGui.Button(Lfp.Busy ? "保存中…##lfpSave" : state.Published ? "保存更改##lfpSave" : "创建资料##lfpSave"))
                Lfp.SaveProfile(draft, lfpDraftVisibility, lfpDraftHidden);
        }
        if (state.Published && dirty)
        {
            ImGui.SameLine();
            if (ImGui.Button("撤销编辑##lfpUndo")) lfpDraft = null;
        }
        ImGui.SameLine();
        if (problem is not null)
            Status.Inline(StatusKind.Caution, draft.DisplayName.Trim().Length == 0 ? "请填写显示名称后继续。" : problem);
        else if (state.Published && dirty)
            Status.Inline(StatusKind.Info, "有未保存的更改。");
        else if (state.Published)
            ImGui.TextColored(Theme.TextMuted, "已全部保存。");
    }

    private bool LfpChanged(LookingForPairState state, LfpProfileFields draft)
    {
        var saved = state.Fields;
        return lfpDraftVisibility != state.Visibility || lfpDraftHidden != state.Hidden
            || draft.DisplayName.Trim() != saved.DisplayName.Trim() || (draft.Pronouns ?? "").Trim() != (saved.Pronouns ?? "").Trim()
            || draft.Race != saved.Race || draft.Gender != saved.Gender || draft.Role != saved.Role || draft.Seeking != saved.Seeking
            || draft.DataCenter != saved.DataCenter || draft.Bio.Trim() != saved.Bio.Trim();
    }

    /// The rarely used settings, folded away so the form stays short.
    private void DrawLfpProfileMore(LookingForPairState state)
    {
        ImGui.Spacing();
        if (!ImGui.CollapsingHeader("更多##lfpMore")) return;
        var show = state.ShowPictures;
        if (Layout.WrappedCheckbox("显示他人的头像##lfpShowPics", ref show))
        {
            state.ShowPictures = show;
            plugin.Configuration.Save();
        }
        if (state.Published && ConfirmDelete.Button("lfpDelete", "你的资料", "删除资料",
                "中继服务器将删除你的资料、头像和待回应的点赞。匹配与聊天记录会保留。"))
            Lfp.DeleteProfile();
        if (state.Published) ImGui.SameLine();
        if (ImGui.Button("撤回成年确认##lfpWithdraw")) ImGui.OpenPopup("lfpWithdrawConfirm");
        if (ImGui.BeginPopup("lfpWithdrawConfirm"))
        {
            ImGui.TextUnformatted("要撤回成年确认吗？你的个人资料将被删除。");
            if (ConfirmDelete.DestructiveButton("撤回"))
            {
                Lfp.WithdrawAttestation();
                lfpAdultChecked = lfpRulesChecked = false;
                lfpDraft = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
    }

    // ---- browse ------------------------------------------------------------------------------------------------------

    private void DrawLfpBrowse()
    {
        using (Section.Begin("lfpCodeLookup", "有资料码？"))
        {
            Layout.ItemWidth(160);
            ImGui.InputTextWithHint("##lfpCodeInput", "ABCDE-FGHJK", ref lfpCodeInput, 24);
            ImGui.SameLine();
            using (ImRaii.Disabled(Lfp.Busy || lfpCodeInput.Trim().Length == 0))
                if (ImGui.Button("查找##lfpLookup")) Lfp.LookupCode(lfpCodeInput);
            if (Lfp.CodeResult is { } found)
            {
                DrawLfpCard(found, "code");
                if (ImGui.SmallButton("关闭##lfpCodeClose")) Lfp.ClearCodeResult();
            }
        }

        using (Section.Begin("lfpBrowseFilters", "筛选"))
        {
            var changed = false;
            changed |= LfpFilter("身份##lfpFRole", LookingForPairService.Roles, LookingForPairService.RoleNames, () => Lfp.FilterRole, v => Lfp.FilterRole = v);
            ImGui.SameLine();
            changed |= LfpFilter("寻找##lfpFSeek", LookingForPairService.Seeking, LookingForPairService.SeekingNames, () => Lfp.FilterSeeking, v => Lfp.FilterSeeking = v);
            changed |= LfpFilter("数据中心##lfpFDc", LookingForPairService.DataCenters, LookingForPairService.DataCenterNames, () => Lfp.FilterDataCenter, v => Lfp.FilterDataCenter = v);
            ImGui.SameLine();
            changed |= LfpFilter("种族##lfpFRace", LookingForPairService.Races, LookingForPairService.RaceNames, () => Lfp.FilterRace, v => Lfp.FilterRace = v);
            changed |= LfpFilter("性别##lfpFGender", LookingForPairService.Genders, LookingForPairService.GenderNames, () => Lfp.FilterGender, v => Lfp.FilterGender = v);
            ImGui.SameLine();
            using (ImRaii.Disabled(Lfp.Busy))
                if (ImGui.Button("刷新##lfpRefresh") || changed) Lfp.LoadBrowse();
        }

        using (Section.Begin("lfpBrowseList"))
        {
            if (!plugin.Configuration.LookingForPair.Published)
                Status.Line(StatusKind.Info, "你可以先浏览，创建资料后即可点赞。");
            if (Lfp.BrowseLoaded && Lfp.Browse.Count == 0)
                IconGlyph.WrappedDisabled(Lfp.NextCursor is null ? "暂无可显示的资料。请调整筛选条件或稍后再试。" : "已跳过本页所有人，请加载更多。");
            foreach (var profile in Lfp.Browse.ToList())
                DrawLfpCard(profile, "browse");
            if (Lfp.NextCursor is not null)
                using (ImRaii.Disabled(Lfp.Busy))
                    if (ImGui.Button("加载更多##lfpMore")) Lfp.LoadBrowse(more: true);
        }
    }

    private static bool LfpFilter(string label, string[] ids, string[] names, Func<string?> get, Action<string?> set)
    {
        var before = get();
        Layout.ItemWidth(130);
        var picked = LfpComboNarrow(label, ids, names, before);
        if (picked == before) return false;
        set(picked);
        return true;
    }

    private static string? LfpComboNarrow(string label, string[] ids, string[] names, string? current)
    {
        var preview = current is null ? "不限" : LookingForPairService.NameOf(ids, names, current);
        if (!ImGui.BeginCombo(label, preview)) return current;
        var picked = current;
        if (ImGui.Selectable("不限", current is null)) picked = null;
        for (var i = 0; i < ids.Length; i++)
            if (ImGui.Selectable(names[i], ids[i] == current)) picked = ids[i];
        ImGui.EndCombo();
        return picked;
    }

    /// One profile with Like, Skip (browse only) and Block.
    private void DrawLfpCard(LfpProfileWire profile, string context)
    {
        using var id = ImRaii.PushId($"{context}{profile.ProfileId}");
        using (LfpItem())
        {
            var fields = profile.Fields.ToFields();
            if (DrawLfpSummary(fields, profile.Picture, null)) ViewLfp(fields, profile.Picture, profile, null, context);
            if (ImGui.Button("查看资料")) ViewLfp(fields, profile.Picture, profile, null, context);
            ImGui.SameLine();
            using (ImRaii.Disabled(Lfp.Busy))
            {
                if (ImGui.Button("喜欢")) Lfp.Like(profile);
                if (context == "browse")
                {
                    ImGui.SameLine();
                    if (ImGui.Button("跳过")) Lfp.Skip(profile);
                }
                ImGui.SameLine();
                if (ImGui.Button("屏蔽")) ImGui.OpenPopup("lfpBlockConfirm");
            }
            if (ImGui.BeginPopup("lfpBlockConfirm"))
            {
                ImGui.TextUnformatted($"确定屏蔽 {profile.Fields.DisplayName} 吗？双方将无法再看到彼此。");
                if (ConfirmDelete.DestructiveButton("屏蔽"))
                {
                    Lfp.BlockProfile(profile);
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
        }
    }

    /// Picture, name, pronouns, what they are and seek, and the start of the bio. True when the picture or "Read more"
    /// was clicked, to open the viewer.
    private bool DrawLfpSummary(LfpProfileFields f, string? picture, string? extraLine)
    {
        var size = Layout.Scaled(72f);
        if (Lfp.PictureFor(picture) is { } path) LfpImage(path, size);
        else LfpPlaceholder(f.DisplayName, size);
        var open = ImGui.IsItemClicked();
        if (ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip("查看资料");
        }
        ImGui.SameLine();
        ImGui.BeginGroup();
        DrawLfpSummaryText(f, extraLine);
        ImGui.EndGroup();
        if (f.Bio.Length == 0) return open;

        var (preview, cut) = LfpBioPreview(f.Bio);
        ImGui.TextWrapped(preview);
        if (cut)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.AccentHover))
                ImGui.TextUnformatted("展开全文");
            if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            open |= ImGui.IsItemClicked();
        }
        return open;
    }

    /// The bio cut to a few lines and characters, at a word break where there is one.
    private static (string Text, bool Cut) LfpBioPreview(string bio)
    {
        var text = bio.Trim().Replace("\r", "");
        var lines = text.Split('\n');
        var cut = false;
        if (lines.Length > LfpBioPreviewLines)
        {
            text = string.Join('\n', lines.Take(LfpBioPreviewLines));
            cut = true;
        }
        var runes = text.EnumerateRunes().ToList();
        if (runes.Count > LfpBioPreviewChars)
        {
            text = string.Concat(runes.Take(LfpBioPreviewChars).Select(r => r.ToString()));
            var space = text.LastIndexOfAny([' ', '\n']);
            if (space > LfpBioPreviewChars / 2) text = text[..space];
            cut = true;
        }
        return (cut ? text.TrimEnd() + "…" : text, cut);
    }

    private void ViewLfp(LfpProfileFields fields, string? picture, LfpProfileWire? profile, LfpMatchState? match, string context)
    {
        lfpViewing = (fields, picture, profile, match, context);
        lfpViewerOpening = true;
    }

    /// A profile at full size: big picture, every field, the whole bio, and the actions of where it was opened from.
    private void DrawLfpViewer()
    {
        // ImGui keeps the ### in the id, so opening and drawing must both use it.
        const string id = "###lfpProfileViewer";
        if (lfpViewing is not { } v) return;
        if (lfpViewerOpening)
        {
            ImGui.OpenPopup(id);
            lfpViewerOpening = false;
        }
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f));
        ImGui.SetNextWindowSize(new Vector2(Layout.Scaled(460f), Layout.Scaled(560f)), ImGuiCond.Appearing);
        var open = true;
        if (!ImGui.BeginPopupModal($"{v.Fields.DisplayName}{id}", ref open))
        {
            if (!open) lfpViewing = null;
            return;
        }

        var footer = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y;
        using (var body = ImRaii.Child("lfpViewerBody", new Vector2(0, -footer)))
        {
            if (body)
            {
                var size = Layout.Scaled(200f);
                ImGui.SetCursorPosX(MathF.Max(0, (ImGui.GetContentRegionAvail().X - size) / 2));
                if (Lfp.PictureFor(v.Picture) is { } path) LfpImage(path, size);
                else LfpPlaceholder(v.Fields.DisplayName, size);
                ImGui.Spacing();
                var character = v.Match?.PeerCharacterName is { } n ? $"角色：{n} @ {v.Match.PeerCharacterWorld}" : null;
                DrawLfpSummaryText(v.Fields, character);
                if (v.Fields.Bio.Length > 0)
                {
                    ImGui.Separator();
                    ImGui.TextWrapped(v.Fields.Bio.Trim());
                }
            }
        }

        ImGui.Separator();
        var close = false;
        using (ImRaii.Disabled(Lfp.Busy))
        {
            if (v.Match is { IsActive: true } match)
            {
                if (ImGui.Button("聊天##lfpViewChat"))
                {
                    plugin.Chat.RequestOpen(match.LocalId);
                    close = true;
                }
                ImGui.SameLine();
            }
            else if (v.Profile is { } profile && v.Context is "browse" or "code")
            {
                if (ImGui.Button("喜欢##lfpViewLike"))
                {
                    Lfp.Like(profile);
                    close = true;
                }
                ImGui.SameLine();
                if (v.Context == "browse" && ImGui.Button("跳过##lfpViewSkip"))
                {
                    Lfp.Skip(profile);
                    close = true;
                }
                if (v.Context == "browse") ImGui.SameLine();
            }
        }
        if (ImGui.Button("关闭##lfpViewClose") || ImGui.IsKeyPressed(ImGuiKey.Escape)) close = true;
        if (close)
        {
            lfpViewing = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private static void DrawLfpSummaryText(LfpProfileFields f, string? extraLine)
    {
        ImGui.TextUnformatted(f.DisplayName);
        if (!string.IsNullOrWhiteSpace(f.Pronouns))
        {
            ImGui.SameLine();
            ImGui.TextColored(Theme.TextMuted, $"({f.Pronouns})");
        }
        var dc = f.DataCenter is null ? "" : $" · {LookingForPairService.NameOf(LookingForPairService.DataCenters, LookingForPairService.DataCenterNames, f.DataCenter)}";
        ImGui.TextColored(Theme.TextMuted,
            $"{LookingForPairService.NameOf(LookingForPairService.Races, LookingForPairService.RaceNames, f.Race)} · {LookingForPairService.NameOf(LookingForPairService.Genders, LookingForPairService.GenderNames, f.Gender)}{dc}");
        ImGui.TextColored(Theme.AccentHover,
            $"{LookingForPairService.NameOf(LookingForPairService.Roles, LookingForPairService.RoleNames, f.Role)}，寻找{LookingForPairService.NameOf(LookingForPairService.Seeking, LookingForPairService.SeekingNames, f.Seeking)}");
        if (extraLine is not null) ImGui.TextColored(Theme.Accent, extraLine);
    }

    /// A list entry: its content, then a separator under it.
    private static IDisposable LfpItem()
    {
        ImGui.Spacing();
        ImGui.BeginGroup();
        return new LfpItemScope();
    }

    private sealed class LfpItemScope : IDisposable
    {
        public void Dispose()
        {
            ImGui.EndGroup();
            ImGui.Spacing();
            ImGui.Separator();
        }
    }

    private static void LfpImage(string path, float size)
    {
        if (File.Exists(path) && Plugin.TextureProvider.GetFromFile(path).TryGetWrap(out var wrap, out _) && wrap.Width > 0)
        {
            var scale = MathF.Min(size / wrap.Width, size / wrap.Height);
            ImGui.Image(wrap.Handle, new Vector2(wrap.Width * scale, wrap.Height * scale));
        }
        else
        {
            ImGui.Dummy(new Vector2(size));
        }
    }

    private static void LfpPlaceholder(string name, float size)
    {
        var pos = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + new Vector2(size), ImGui.GetColorU32(Theme.Accent with { W = 0.35f }), Layout.Scaled(8f));
        var initial = char.ToUpperInvariant(name.TrimStart().FirstOrDefault('?')).ToString();
        var fontSize = size * 0.5f;
        var textSize = ImGui.CalcTextSize(initial) * (fontSize / ImGui.GetFontSize());
        draw.AddText(ImGui.GetFont(), fontSize, pos + (new Vector2(size) - textSize) / 2, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.9f)), initial);
        ImGui.Dummy(new Vector2(size));
    }

    // ---- matches, likes, blocks --------------------------------------------------------------------------------------

    private void DrawLfpMatches(LookingForPairState state)
    {
        var active = state.Matches.Where(m => m.IsActive).OrderBy(m => m.Seen).ThenByDescending(m => m.CreatedAt).ToList();
        var ended = state.Matches.Where(m => !m.IsActive).OrderByDescending(m => m.EndedAt).ToList();
        if (active.Count == 0 && ended.Count == 0)
            IconGlyph.WrappedDisabled("暂无匹配。你喜欢的人也喜欢你时，可在这里与对方聊天。");

        foreach (var match in active)
        {
            using var id = ImRaii.PushId(match.LocalId.ToString("N"));
            using (LfpItem())
            {
                if (!match.Seen) Status.Pill(StatusKind.Ok, "匹配成功！");
                var character = match.PeerCharacterName is { } n ? $"角色：{n} @ {match.PeerCharacterWorld}" : null;
                if (DrawLfpSummary(match.Peer, match.PeerPicture, character)) ViewLfp(match.Peer, match.PeerPicture, null, match, "match");
                ImGui.TextColored(Theme.TextMuted, $"匹配于 {TimeText.Ago(match.CreatedAt)}");
                if (ImGui.Button("查看资料")) ViewLfp(match.Peer, match.PeerPicture, null, match, "match");
                ImGui.SameLine();
                var unread = plugin.Chat.UnreadFor(match.LocalId);
                if (ImGui.Button(unread > 0 ? $"聊天（{unread}）" : "聊天")) plugin.Chat.RequestOpen(match.LocalId);
                ImGui.SameLine();
                using (ImRaii.Disabled(Lfp.Busy))
                {
                    if (ImGui.Button("取消匹配")) ImGui.OpenPopup("lfpUnmatch");
                    ImGui.SameLine();
                    if (ImGui.Button("屏蔽")) ImGui.OpenPopup("lfpBlockMatch");
                }
                if (ImGui.BeginPopup("lfpUnmatch"))
                {
                    ImGui.TextUnformatted($"取消与 {match.Peer.DisplayName} 的匹配吗？双方聊天将结束。");
                    if (ConfirmDelete.DestructiveButton("取消匹配"))
                    {
                        Lfp.Unmatch(match);
                        ImGui.CloseCurrentPopup();
                    }
                    ImGui.EndPopup();
                }
                if (ImGui.BeginPopup("lfpBlockMatch"))
                {
                    ImGui.TextUnformatted($"屏蔽 {match.Peer.DisplayName} 吗？聊天将结束，双方无法再看到彼此。");
                    if (ConfirmDelete.DestructiveButton("屏蔽"))
                    {
                        Lfp.BlockMatch(match);
                        ImGui.CloseCurrentPopup();
                    }
                    ImGui.EndPopup();
                }
            }
        }
        if (lfpTab == "matches" || !Lfp.Attested) Lfp.MarkMatchesSeen();

        if (ended.Count > 0)
        {
            Section.SubHeading("已结束");
            foreach (var match in ended)
            {
                using var id = ImRaii.PushId(match.LocalId.ToString("N"));
                ImGui.TextColored(Theme.TextMuted, $"{match.Label} · 结束于 {TimeText.Ago(match.EndedAt ?? 0)}");
                ImGui.SameLine();
                if (plugin.Chat.History.Find(match.LocalId) is { Messages.Count: > 0 } && ImGui.SmallButton("聊天记录"))
                    plugin.Chat.RequestOpen(match.LocalId);
                ImGui.SameLine();
                if (ConfirmDelete.Button("lfpForget", match.Label, "遗忘", "从本机移除此匹配和聊天记录。", small: true))
                {
                    plugin.Chat.History.Clear(match.LocalId);
                    Lfp.Forget(match);
                }
            }
        }
    }

    private void DrawLfpLiked()
    {
        using var section = Section.Begin("lfpLiked");
        IconGlyph.WrappedDisabled("只有你能看到自己的点赞。对方也喜欢你时才会收到通知。");
        if (Lfp.Likes.Count == 0) IconGlyph.WrappedDisabled("暂无等待回应的点赞。");
        foreach (var profile in Lfp.Likes.ToList())
        {
            using var id = ImRaii.PushId(profile.ProfileId);
            ImGui.TextUnformatted(profile.Fields.DisplayName);
            ImGui.SameLine();
            using (ImRaii.Disabled(Lfp.Busy))
                if (ImGui.SmallButton("撤回喜欢")) Lfp.Unlike(profile);
        }
    }

    private void DrawLfpBlocked()
    {
        using var section = Section.Begin("lfpBlocked");
        if (Lfp.Blocks.Count == 0) IconGlyph.WrappedDisabled("你没有屏蔽任何人。");
        foreach (var block in Lfp.Blocks.ToList())
        {
            using var id = ImRaii.PushId(block.BlockId);
            ImGui.TextUnformatted($"{block.DisplayName} · 屏蔽于 {TimeText.Ago(block.CreatedAt)}");
            ImGui.SameLine();
            using (ImRaii.Disabled(Lfp.Busy))
                if (ImGui.SmallButton("解除屏蔽")) Lfp.Unblock(block);
        }
    }
}
