// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Text;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.Tests.Core;

/// <summary>
///     Pins what the Models and Levels preview says when the native view does not draw a row, and that a row is published
///     only while a picture is drawn, without a window or a WebView.
/// </summary>
/// <remarks>
///     The sentences come from a catalog that echoes each key and its arguments, so these tests pin which sentence is
///     chosen and what it carries, not the English wording; <see cref="EveryKeyIsInTheExploreCatalog" /> checks the
///     wording exists. The F and M names are the fallback conditions of the WebView exit survey.
/// </remarks>
public sealed class MeshPreviewRefusalTests
{
    private static readonly EchoCatalog Echo = new();

    /// <summary>
    ///     A row is published for a native picture or a drawn compatibility picture only: a viewer that could not start
    ///     (the guest without WebView2) or a row without geometry publishes nothing, so export and capture stay off.
    /// </summary>
    /// <param name="nativeShown">Whether a native host shows the row.</param>
    /// <param name="hasGeometry">Whether an encoded compatibility file exists.</param>
    /// <param name="viewerAvailable">Whether the compatibility viewer started.</param>
    /// <param name="expected">Whether the request is published.</param>
    /// <remarks>Near miss: the old rule published whenever encoded bytes existed, drawn or not.</remarks>
    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, true, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, false)]
    public void RowIsPublishedOnlyWhileAPictureIsDrawn(bool nativeShown, bool hasGeometry, bool viewerAvailable,
        bool expected)
    {
        var outcome = nativeShown ? (MeshPreviewRefusal.Outcome?)null
            : MeshPreviewRefusal.Compatibility(hasGeometry, viewerAvailable);
        Assert.Equal(expected, MeshPreviewRefusal.IsPublished(nativeShown, outcome));
    }

    /// <summary>
    ///     F6 on the guest: a refused row with encoded geometry and a viewer that could not start stays unpublished and
    ///     says the adapter's reason and why the viewer is missing, instead of a blank pane.
    /// </summary>
    [Fact]
    public void RefusedRowWithoutAViewerSaysWhyAndStaysUnpublished()
    {
        const string adapterReason = "Animated PSX models are not drawn natively yet.";
        var outcome = MeshPreviewRefusal.Compatibility(true, false);
        Assert.Equal(MeshPreviewRefusal.Outcome.ViewerUnavailable, outcome);
        Assert.False(MeshPreviewRefusal.IsPublished(false, outcome));
        var reason = MeshPreviewRefusal.Reason(Echo, MeshPreviewDecline.None, null, adapterReason);
        var message = MeshPreviewRefusal.Describe(Echo, outcome, reason, null, null,
            "Couldn't find a compatible Webview2 Runtime installation to host WebViews.");
        Assert.Equal("MeshPreview.Message.Refused", message.Summary);
        Assert.Equal(adapterReason + "\n" +
                     "MeshPreview.Reason.ViewerUnavailable(Couldn't find a compatible Webview2 Runtime installation to host WebViews.)",
            message.Reason);
        Assert.Empty(message.NotDrawn);
        Assert.False(message.IsLoading);
    }

    /// <summary>
    ///     The guest has no WebView2 Runtime, and the viewer's start then failed with a null reference: the missing
    ///     runtime is named in its place, after the adapter's reason. A start that fails with the runtime installed is
    ///     unexpected and keeps its own message.
    /// </summary>
    [Fact]
    public void MissingRuntimeIsNamedInPlaceOfTheStartFailure()
    {
        const string adapterReason = "Animated PSX models are not drawn natively yet.";
        var missing = MeshPreviewRefusal.Describe(Echo, MeshPreviewRefusal.Outcome.ViewerUnavailable, adapterReason,
            null, null, "Object reference not set to an instance of an object.", true);
        Assert.Equal("MeshPreview.Message.Refused", missing.Summary);
        Assert.Equal(adapterReason + "\nMeshPreview.Reason.ViewerRuntimeMissing", missing.Reason);
        Assert.Equal("MeshPreview.Reason.ViewerRuntimeMissing", MeshPreviewRefusal.RuntimeMissingKey);
        var unexpected = MeshPreviewRefusal.Describe(Echo, MeshPreviewRefusal.Outcome.ViewerUnavailable,
            adapterReason, null, null, "The page did not answer.", false);
        Assert.Equal(adapterReason + "\nMeshPreview.Reason.ViewerUnavailable(The page did not answer.)",
            unexpected.Reason);
    }

    /// <summary>
    ///     F1, F6 (DHJ Wii course), F7 and PS1 Levels rows on the guest: with no reason named, the message says the
    ///     view does not offer the file to the native renderer yet, not that no native route exists (a PS1 route draws
    ///     the same files' stills).
    /// </summary>
    [Fact]
    public void RowWithoutAReasonSaysTheViewDoesNotOfferIt()
    {
        var message = MeshPreviewRefusal.Describe(Echo, MeshPreviewRefusal.Outcome.ViewerUnavailable, null, null,
            null, null);
        Assert.Equal("MeshPreview.Message.Refused", message.Summary);
        Assert.Equal("MeshPreview.Reason.NotOffered\nMeshPreview.Reason.ViewerUnavailableUnknown", message.Reason);
    }

    /// <summary>
    ///     F2, F5 and F9 on the guest: a native failure leads the message and its line, and no route is said to be
    ///     missing, because one exists and failed.
    /// </summary>
    [Fact]
    public void NativeFailureWithoutAViewerNamesTheFailure()
    {
        var message = MeshPreviewRefusal.Describe(Echo, MeshPreviewRefusal.Outcome.ViewerUnavailable, null, null,
            "The draw-route constructor refused revision 5.", "WebView2 init failed");
        Assert.Equal("MeshPreview.Message.NativeFailed", message.Summary);
        Assert.Equal("MeshPreview.Reason.NativeFailure(The draw-route constructor refused revision 5.)\n" +
                     "MeshPreview.Reason.ViewerUnavailable(WebView2 init failed)", message.Reason);
    }

    /// <summary>F3: each decline of the native PS2 level view is named instead of reaching only the debugger.</summary>
    /// <param name="decline">The decline.</param>
    /// <param name="detail">The reader's message or the BSP route's reason.</param>
    /// <param name="expected">The reason line.</param>
    /// <remarks>The decline is passed as its number: a public test cannot take the application's internal type.</remarks>
    [Theory]
    [InlineData((int)MeshPreviewDecline.LevelObjectsHidden, null, "MeshPreview.Decline.LevelObjectsHidden")]
    [InlineData((int)MeshPreviewDecline.CollisionOverlayShown, null, "MeshPreview.Decline.CollisionOverlay")]
    [InlineData((int)MeshPreviewDecline.ExplicitTexturePath, null, "MeshPreview.Decline.TexturePath")]
    [InlineData((int)MeshPreviewDecline.NoDrawableGeometry, null, "MeshPreview.Decline.NoGeometry")]
    [InlineData((int)MeshPreviewDecline.InputFailure, "Unexpected end of stream.",
        "MeshPreview.Decline.InputFailure(Unexpected end of stream.)")]
    [InlineData((int)MeshPreviewDecline.RouteRefused, "Material 3 uses an unsupported blend.",
        "MeshPreview.Decline.Refused(Material 3 uses an unsupported blend.)")]
    public void LevelViewDeclinesAreNamed(int decline, string? detail, string expected)
    {
        Assert.Equal(expected, MeshPreviewRefusal.Reason(Echo, (MeshPreviewDecline)decline, detail, null));
    }

    /// <summary>
    ///     F3 with F6, F4 and F8: the level view's decline comes first and the adapter's own reason after it; a row with
    ///     neither has no reason.
    /// </summary>
    [Fact]
    public void ReasonsAreJoinedInOrderAndNoneGivesNull()
    {
        Assert.Equal("MeshPreview.Decline.LevelObjectsHidden\nThe placed scene references an unknown texture stage.",
            MeshPreviewRefusal.Reason(Echo, MeshPreviewDecline.LevelObjectsHidden, null,
                "The placed scene references an unknown texture stage."));
        Assert.Equal("Material 2 needs an unsupported combiner.",
            MeshPreviewRefusal.Reason(Echo, MeshPreviewDecline.None, null, "Material 2 needs an unsupported combiner."));
        Assert.Null(MeshPreviewRefusal.Reason(Echo, MeshPreviewDecline.None, null, null));
        Assert.Null(MeshPreviewRefusal.Reason(Echo, MeshPreviewDecline.None, "ignored without a decline", " "));
    }

    /// <summary>
    ///     F0-F9 on a machine with WebView2: the compatibility picture keeps its description and gains the reason on the
    ///     next line; without a reason the line is unchanged.
    /// </summary>
    [Fact]
    public void CompatibilityPictureCarriesTheReasonUnderIt()
    {
        Assert.Equal("PSX | 812 triangles | 40 KB\nMeshPreview.NativeViewReason(Stitched references are not drawn.)",
            MeshPreviewRefusal.CompatibilityInfo(Echo, "PSX | 812 triangles | 40 KB", "Stitched references are not drawn."));
        Assert.Equal("PSX | 812 triangles | 40 KB",
            MeshPreviewRefusal.CompatibilityInfo(Echo, "PSX | 812 triangles | 40 KB", null));
        Assert.Equal("MeshPreview.Reason.NativeFailure(Device removed.)",
            MeshPreviewRefusal.NativeFailure(Echo, "Device removed."));
    }

    /// <summary>
    ///     M2: a refused row without a compatibility file (a DHJ handset track) says the refusal once, although the
    ///     result repeats it as its error; a file without geometry and without a reason keeps the old sentence.
    /// </summary>
    [Fact]
    public void RowWithoutGeometrySaysItsRefusalOnce()
    {
        const string refusal = "The track uses a primitive the handset renderer does not draw.";
        var refused = MeshPreviewRefusal.Describe(Echo, MeshPreviewRefusal.Outcome.NoGeometry, refusal, refusal,
            null, null);
        Assert.Equal("MeshPreview.Message.Refused", refused.Summary);
        Assert.Equal(refusal, refused.Reason);
        var empty = MeshPreviewRefusal.Describe(Echo, MeshPreviewRefusal.Outcome.NoGeometry, null, null, null, null);
        Assert.Equal("MeshPreview.Message.NoGeometry", empty.Summary);
        Assert.Null(empty.Reason);
        var failed = MeshPreviewRefusal.Describe(Echo, MeshPreviewRefusal.Outcome.NoGeometry, null, null,
            "Device removed.", null);
        Assert.Equal("MeshPreview.Message.NativeFailed", failed.Summary);
        Assert.Equal("MeshPreview.Reason.NativeFailure(Device removed.)", failed.Reason);
    }

    /// <summary>M1 and M3: a failed preparation or fallback says preview failed, the native failure first.</summary>
    [Fact]
    public void FailedPreviewNamesTheNativeFailureThenTheError()
    {
        var preparation = MeshPreviewRefusal.Describe(Echo, MeshPreviewRefusal.Outcome.Failed, null,
            "The PSX file ends inside its object table.", null, null);
        Assert.Equal("MeshPreview.Message.Failed", preparation.Summary);
        Assert.Equal("The PSX file ends inside its object table.", preparation.Reason);
        var fallback = MeshPreviewRefusal.Describe(Echo, MeshPreviewRefusal.Outcome.Failed, null,
            "The encoder ran out of memory.", "Device removed.", null);
        Assert.Equal("MeshPreview.Reason.NativeFailure(Device removed.)\nThe encoder ran out of memory.",
            fallback.Reason);
    }

    /// <summary>A drawn row has no message, and an undefined outcome or decline is refused.</summary>
    [Fact]
    public void DrawnOrUndefinedInputsHaveNoMessage()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MeshPreviewRefusal.Describe(Echo, MeshPreviewRefusal.Outcome.Drawn, null, null, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MeshPreviewRefusal.Describe(Echo, (MeshPreviewRefusal.Outcome)99, null, null, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MeshPreviewRefusal.Reason(Echo, (MeshPreviewDecline)99, null, null));
    }

    /// <summary>Every sentence the preview says exists in the Explore catalog, with the arguments it is given.</summary>
    /// <param name="key">The sentence's key.</param>
    /// <param name="arguments">How many arguments it is given.</param>
    [Theory]
    [InlineData("MeshPreview.Message.Refused", 0)]
    [InlineData("MeshPreview.Message.NoGeometry", 0)]
    [InlineData("MeshPreview.Message.NativeFailed", 0)]
    [InlineData("MeshPreview.Message.Failed", 0)]
    [InlineData("MeshPreview.Reason.NotOffered", 0)]
    [InlineData("MeshPreview.Reason.NativeFailure", 1)]
    [InlineData("MeshPreview.Reason.ViewerUnavailable", 1)]
    [InlineData("MeshPreview.Reason.ViewerUnavailableUnknown", 0)]
    [InlineData("MeshPreview.Reason.ViewerRuntimeMissing", 0)]
    [InlineData("MeshPreview.NativeViewReason", 1)]
    [InlineData("MeshPreview.Decline.LevelObjectsHidden", 0)]
    [InlineData("MeshPreview.Decline.CollisionOverlay", 0)]
    [InlineData("MeshPreview.Decline.TexturePath", 0)]
    [InlineData("MeshPreview.Decline.NoGeometry", 0)]
    [InlineData("MeshPreview.Decline.InputFailure", 1)]
    [InlineData("MeshPreview.Decline.Refused", 1)]
    public void EveryKeyIsInTheExploreCatalog(string key, int arguments)
    {
        var catalog = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
        var template = catalog.GetString(key);
        Assert.NotEqual(key, template);
        Assert.False(string.IsNullOrWhiteSpace(template));
        Assert.Equal(arguments, CompositeFormat.Parse(template).MinimumArgumentCount);
    }

    /// <summary>Echoes each key, with its arguments in brackets, so tests pin the choice and not the wording.</summary>
    private sealed class EchoCatalog : IStringCatalog
    {
        public CultureInfo Culture => CultureInfo.InvariantCulture;

        public string GetString(string key) => key;

        public string Format(string key, params object?[] arguments) =>
            key + "(" + string.Join("|", arguments) + ")";
    }
}
