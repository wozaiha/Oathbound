using Oathbound.Plugin.Rulebook;
using Xunit;

namespace Oathbound.Plugin.Tests;

public class LocalizationTests
{
    [Theory]
    [InlineData(CardPile.Reward, "deck draw reward", "抽一张奖励牌")]
    [InlineData(CardPile.Punishment, "deck draw punishment", "抽一张惩罚牌")]
    public void Card_draw_commands_keep_their_wire_format(CardPile pile, string command, string description)
    {
        Assert.Equal(command, CardPiles.DrawCommand(pile));
        Assert.Null(ConsequenceValidator.Check(command));
        Assert.Equal(description, ConsequenceText.Describe(command));
    }
}
