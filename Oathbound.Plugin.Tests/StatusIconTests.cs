using Oathbound.Plugin.Commands;
using Oathbound.Plugin.UI;
using Xunit;

namespace Oathbound.Plugin.Tests;

public class StatusIconTests
{
    [Fact]
    public void OverlayIconsKeepSlotOrderWithoutGameData()
        => Assert.Equal(new uint[] { 215005, 215534, 215003 }, StatusIconOverlay.ResolveIconIds());

    [Theory]
    [InlineData(BuiltinMoodleKind.Collared, 215026)]
    [InlineData(BuiltinMoodleKind.Leashed, 215534)]
    [InlineData(BuiltinMoodleKind.Caged, 215002)]
    [InlineData(BuiltinMoodleKind.Restrained, 215003)]
    [InlineData(BuiltinMoodleKind.Gagged, 215005)]
    [InlineData(BuiltinMoodleKind.Blindfolded, 215012)]
    public void BuiltinIconsAreAvailableWithoutGameData(BuiltinMoodleKind kind, int expected)
    {
        Assert.True(BuiltinMoodles.TryGet(BuiltinMoodles.IdOf(kind), out var moodle));
        Assert.Equal(expected, moodle.IconId);
    }
}
