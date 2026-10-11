using System.CommandLine;
using System.CommandLine.Invocation;
using System.Globalization;
using System.Text.Json;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks production command output and borrowed lifetimes without launching converters or redirecting Console.</summary>
public sealed class CapabilitiesCommandTests
{
    /// <summary>Invokes the real command and verifies additive script registrations with the unchanged video requirements.</summary>
    /// <returns>Completion after the production JSON is parsed and its invariant descriptor is checked.</returns>
    [Fact]
    public async Task CommandReportsActualRegisteredExecutableRequirements()
    {
        using var output = new MemoryStream();
        var parsed = CapabilitiesCommand.Create(output).Parse([]);
        Assert.Empty(parsed.Errors);

        var exitCode = await parsed.InvokeAsync(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        output.Position = 0;
        using var report = await JsonDocument.ParseAsync(output,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, report.RootElement.GetProperty("schemaVersion").GetInt32());
        var operations = report.RootElement.GetProperty("operations").EnumerateArray().ToArray();
        Assert.Equal(["script.export", "script.export.batch", "video.convert.batch"],
            operations.Select(static item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(["Script.Export", "Script.ExportBatch"], operations.Take(2)
            .Select(static item => item.GetProperty("displayNameKey").GetString()).ToArray());
        foreach (var script in operations.Take(2))
        {
            Assert.Equal(["script"], script.GetProperty("mediaKinds").EnumerateArray()
                .Select(static item => item.GetString()).ToArray());
            Assert.Equal(["windows", "linux", "macos"], script.GetProperty("platforms").EnumerateArray()
                .Select(static item => item.GetString()).ToArray());
            Assert.Empty(script.GetProperty("requiredDependencies").EnumerateArray());
        }
        var operation = operations[2];
        Assert.Equal("video.convert.batch", operation.GetProperty("id").GetString());
        Assert.Equal("Video.Convert", operation.GetProperty("displayNameKey").GetString());
        Assert.Equal(["video"], operation.GetProperty("mediaKinds").EnumerateArray()
            .Select(static item => item.GetString()).ToArray());
        Assert.Equal(["windows", "linux", "macos"], operation.GetProperty("platforms").EnumerateArray()
            .Select(static item => item.GetString()).ToArray());
        Assert.Equal(["ffmpeg"], operation.GetProperty("requiredDependencies").EnumerateArray()
            .Select(static item => item.GetString()).ToArray());
    }

    /// <summary>Verifies that invoking the production command does not dispose its caller-owned destination.</summary>
    /// <returns>Completion after another write succeeds on the same output.</returns>
    [Fact]
    public async Task CommandLeavesBorrowedOutputOpen()
    {
        using var output = new MemoryStream();
        var exitCode = await CapabilitiesCommand.Create(output).Parse([]).InvokeAsync(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        Assert.True(output.CanWrite);
        var reportLength = output.Length;
        output.WriteByte(0x20);
        Assert.Equal(reportLength + 1, output.Length);
    }

    /// <summary>Checks that report bytes remain invariant when the current formatting and UI cultures change.</summary>
    /// <returns>Completion after both production reports match and the original cultures are restored.</returns>
    [Fact]
    public async Task CommandOutputIsCultureInvariant()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        using var english = new MemoryStream();
        using var french = new MemoryStream();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var englishExitCode = await CapabilitiesCommand.Create(english).Parse([]).InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken);

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            var frenchExitCode = await CapabilitiesCommand.Create(french).Parse([]).InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken);

            Assert.Equal(0, englishExitCode);
            Assert.Equal(0, frenchExitCode);
            Assert.NotEmpty(english.ToArray());
            Assert.Equal(english.ToArray(), french.ToArray());
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    /// <summary>Checks that pre-cancellation propagates the invocation token without writing or closing the output.</summary>
    /// <returns>Completion after the original cancellation and unchanged destination are verified.</returns>
    [Fact]
    public async Task CommandPreCancellationPreservesTokenAndBorrowedOutput()
    {
        using var output = new MemoryStream();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var parsed = CapabilitiesCommand.Create(output).Parse([]);
        var action = Assert.IsAssignableFrom<AsynchronousCommandLineAction>(parsed.CommandResult.Command.Action);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            action.InvokeAsync(parsed, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Empty(output.ToArray());
        Assert.True(output.CanWrite);
    }
}
