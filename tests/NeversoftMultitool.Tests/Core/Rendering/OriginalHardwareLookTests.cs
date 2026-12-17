// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

/// <summary>
///     Pins the look every viewer starts with to <see cref="OriginalHardwareLook.Default" />: a place is seen without
///     the console's warped textures and reduced colours until the user turns one on. mesh-viewer.html has no test
///     harness, so its starting value and its live switch are pinned by its source text, as the other viewer contract
///     tests do.
/// </summary>
public sealed class OriginalHardwareLookTests
{
    [Fact]
    public void Default_DrawsWithoutTheConsolesLimits()
    {
        Assert.False(OriginalHardwareLook.Default.WarpedTextures);
        Assert.False(OriginalHardwareLook.Default.ReducedColors);
    }

    [Fact]
    public void ViewerPage_StartsWithTheCoreDefault()
    {
        var look = OriginalHardwareLook.Default;

        Assert.Contains($"let originalHardware = {{ warpedTextures: {Script(look.WarpedTextures)}, " +
                        $"reducedColors: {Script(look.ReducedColors)} }};", ReadViewer());
    }

    [Fact]
    public void ViewerPage_ChangesTheLookWithoutRecompiling()
    {
        var source = ReadViewer();

        Assert.Contains("window.setOriginalHardware = setOriginalHardware;", source);
        // Both are uniforms of the PS1 program, so turning one on changes values, not the compiled program.
        Assert.Contains("uniform float psxWarpedTextures;", source);
        Assert.Contains("uniform float psxReducedColors;", source);
        Assert.Contains("psxWarpedTextures >= 0.5 && psxFlags.z >= 0.5", source);
        Assert.Contains("psxReducedColors >= 0.5", source);
    }

    private static string Script(bool value) => value ? "true" : "false";

    private static string ReadViewer()
    {
        var directory = AppContext.BaseDirectory;
        for (var i = 0; i < 8; i++)
        {
            var candidate = Path.Combine(directory, "src", "NeversoftMultitool", "Assets", "mesh-viewer.html");
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }

            var parent = Directory.GetParent(directory);
            if (parent == null)
            {
                break;
            }

            directory = parent.FullName;
        }

        Assert.Skip("mesh-viewer.html not found");
        return string.Empty;
    }
}
