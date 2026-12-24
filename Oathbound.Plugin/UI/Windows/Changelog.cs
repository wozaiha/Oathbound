namespace Oathbound.Plugin.UI;

public sealed record ChangelogSection(string Heading, string[] Items);

public sealed record ChangelogEntry(string Version, string Date, string Title, ChangelogSection[] Sections);

/// Only the current release's notes; replace them with every release. The window opens once per update, and only
/// when Latest is for the version being loaded.
public static class Changelog
{
    public static readonly ChangelogEntry Latest =
        new("0.3.8.3", "2026-12-23", "传送后保留状态效果",
        [
            new("固定",
            [
                "主人在 Moodles 页为你编写的状态不再因传送或进入房屋而消失。加载完成后，Oathbound 会按剩余时长恢复这些状态。",
                "每次加载后，Oathbound 会延长对所施加状态的监测时间，即使 Moodles 在数秒后才移除状态，也能恢复。",
            ]),
        ]);
}
