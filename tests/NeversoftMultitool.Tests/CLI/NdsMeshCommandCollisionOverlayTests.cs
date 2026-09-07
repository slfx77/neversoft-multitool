using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NdsMeshCommandCollisionOverlayTests
{
    [Fact]
    public void CollisionOverlayOptionIsAcceptedOnTheLevelsRoute()
    {
        var result = NdsMeshCommand.Create().Parse(
            ["missing.nds", "--levels", "--collision-overlay"]);

        Assert.Empty(result.Errors);
        Assert.Equal(1, result.Invoke());
    }
}
