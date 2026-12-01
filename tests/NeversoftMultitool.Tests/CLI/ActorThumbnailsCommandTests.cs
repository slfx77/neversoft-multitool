using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ActorThumbnailsCommandTests
{
    [Fact]
    public void RegisteredSchemaRequiresInstallAndOutput()
    {
        var root = Program.BuildRootCommand();
        Assert.NotEmpty(root.Parse(["generate-actor-thumbnails", ".", "--size", "96"]).Errors);
        Assert.NotEmpty(root.Parse(["generate-actor-thumbnails", "-o", "portraits"]).Errors);
        Assert.Empty(root.Parse(["generate-actor-thumbnails", ".", "--output", "portraits"]).Errors);
    }

    [Theory]
    [InlineData("-o", false, 96)]
    [InlineData("--output", true, 256)]
    public async Task ExportsWithRequestedDirectorySizeAndInvocationStreams(string option, bool setSize, int pixels)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var target = Path.Combine("portraits", "THPS3");
        var command = ActorThumbnailsCommand.Create((install, folder, size, stdout, stderr, token) =>
        {
            Assert.Equal(Path.GetFullPath("."), install);
            Assert.Equal(Path.GetFullPath(target), folder);
            Assert.Equal(pixels, size);
            Assert.Same(output, stdout);
            Assert.Same(error, stderr);
            Assert.True(token.CanBeCanceled);
            return Task.FromResult(3);
        });
        List<string> args = [".", option, target];
        if (setSize)
        {
            args.AddRange(["--size", pixels.ToString(CultureInfo.InvariantCulture)]);
        }
        var parsed = command.Parse(args.ToArray());
        Assert.Empty(parsed.Errors);
        Assert.Equal(3, await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(".", "0", "between 1 and 1024")]
    [InlineData(".", "1025", "between 1 and 1024")]
    [InlineData("missing-nmt-game-install-folder", "96", "does not exist")]
    public async Task RefusesInvalidRequestBeforeRendering(string install, string pixels, string expected)
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var command = ActorThumbnailsCommand.Create((_, _, _, _, _, _) => throw new InvalidOperationException());
        var parsed = command.Parse([install, "-o", "portraits", "--size", pixels]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(1, await parsed.InvokeAsync(new InvocationConfiguration
        {
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken));
        Assert.Contains(expected, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PortableCommandReportsUnsupportedBeforeOpeningInstall()
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = ActorThumbnailsCommand.Create(null).Parse(["missing-nmt-game-install-folder", "-o", "portraits"]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(2, await parsed.InvokeAsync(new InvocationConfiguration
        {
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken));
        Assert.Contains("Windows build and Direct3D 12", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenderedPortraitsUseTheirOwnExporter()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var command = ActorThumbnailsCommand.Create(
            (_, _, _, _, _, _) => throw new InvalidOperationException("Default artwork exporter was called."),
            (install, folder, size, stdout, _, token) =>
            {
                Assert.Equal(Path.GetFullPath("."), install);
                Assert.Equal(Path.GetFullPath("portraits"), folder);
                Assert.Equal(128, size);
                Assert.Same(output, stdout);
                Assert.True(token.CanBeCanceled);
                return Task.FromResult(3);
            });
        var parsed = command.Parse([".", "-o", "portraits", "--rendered-portraits", "--size", "128"]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(3, await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PortableRenderedPortraitsRefuseBeforeOpeningSourceOrSelectingArtwork()
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var command = ActorThumbnailsCommand.Create(
            (_, _, _, _, _, _) => throw new InvalidOperationException("Default artwork exporter was called."));
        var parsed = command.Parse(["missing-nmt-game-install-folder", "--rendered-portraits", "-o", "portraits"]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(2, await parsed.InvokeAsync(new InvocationConfiguration
        {
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken));
        Assert.Contains("Rendered PSP portraits require", error.ToString(), StringComparison.Ordinal);
    }
}
