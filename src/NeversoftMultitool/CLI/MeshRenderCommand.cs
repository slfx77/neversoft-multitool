using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.CLI;

/// <summary>Captures an admitted original static mesh or placed DDM through the same native renderer as the GUI.</summary>
public static class MeshRenderCommand
{
    internal const string UnsupportedPlatformMessage =
        "Native mesh rendering requires the Windows build and Direct3D 12. " +
        "The portable build does not support this native capture operation.";

    public static Command Create()
    {
#if WINDOWS_GUI
        return Create(MeshNativeRenderService.RenderAsync, Console.Out);
#else
        return Create(null, Console.Out);
#endif
    }

    /// <summary>Uses the production parser and validation with a borrowed output and capture operation.</summary>
    internal static Command Create(Func<MeshRenderOptions, Action<string>, CancellationToken, Task>? render,
        TextWriter output)
    {
        var input = new Argument<string>("input")
        {
            Description = "One original static mesh file (DDM including admitted placed DDM, supported DFF, source-unlit PSX v3/v6, or carved GBA character); companions resolve beside the source"
        };
        var destination = new Option<string?>("-o", "--output")
        {
            Description = "Output directory (default: beside the input); existing PNGs are overwritten"
        };
        var size = new Option<int>("-s", "--size")
        {
            Description = "PNG long edge in pixels (16..4096)",
            DefaultValueFactory = _ => 512
        };
        var azimuth = new Option<float>("--azimuth")
        {
            Description = "Orbit azimuth in degrees",
            DefaultValueFactory = _ => -90
        };
        var elevation = new Option<float>("--elevation")
        {
            Description = "Orbit elevation in degrees",
            DefaultValueFactory = _ => 10
        };
        var preset = new Option<string?>("--preset")
        {
            Description = "Use object-review for the existing five named views"
        };
        var texture = new Option<string?>("--tex")
        {
            Description = "Explicit texture file or directory for supported DFF texture lookup"
        };
        var ddx = new Option<string?>("--ddx")
        {
            Description = "DDX texture archive directory for DDM files"
        };
        var textures = new Option<string?>("-t", "--textures")
        {
            Description = "Directory with extracted DDX texture PNGs for DDM files"
        };
        var command = new Command("mesh-render",
            "Render an admitted original static mesh or placed DDM to PNG using native Direct3D 12 (Windows only); placed DDM uses opaque source-domain output; no GLB conversion or fallback");
        command.Arguments.Add(input);
        command.Options.Add(destination);
        command.Options.Add(size);
        command.Options.Add(azimuth);
        command.Options.Add(elevation);
        command.Options.Add(preset);
        command.Options.Add(texture);
        command.Options.Add(ddx);
        command.Options.Add(textures);
        command.SetAction((parsed, token) => ExecuteAsync(new MeshRenderOptions(
            parsed.GetValue(input)!, parsed.GetValue(destination), parsed.GetValue(size),
            parsed.GetValue(azimuth), parsed.GetValue(elevation), parsed.GetValue(preset),
            parsed.GetValue(texture), parsed.GetValue(ddx), parsed.GetValue(textures)), render, output, token));
        return command;
    }

    internal static async Task<int> ExecuteAsync(MeshRenderOptions options,
        Func<MeshRenderOptions, Action<string>, CancellationToken, Task>? render, TextWriter output,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (render is null)
        {
            await output.WriteLineAsync(UnsupportedPlatformMessage).ConfigureAwait(false);
            return 2;
        }
        var published = 0;
        try
        {
            Validate(options);
            await render(options, path =>
            {
                published++;
                output.WriteLine($"Rendered: {path}");
            }, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"Done: {published} PNG image(s) rendered.").ConfigureAwait(false);
            return 0;
        }
        catch (Exception failure)
        {
            // Do not normalize errors that still own native, writer or original-source prerequisites.
            if (DdxCompanionTextureCache.GetRetirement(failure) is { } retirement)
            {
                try
                {
                    await retirement.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanup)
                {
                    failure.Data[MeshExportCliOptions.PendingRetirementDataKey] = retirement;
                    failure.Data["MeshRenderCommand.RetirementCleanupFailure"] = cleanup;
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
                }
            }
            if (failure is OperationCanceledException)
            {
                throw;
            }
            await output.WriteLineAsync($"Native mesh render failed after {published} completed PNG image(s): {failure.Message}")
                .ConfigureAwait(false);
            return 1;
        }
    }

    internal static void Validate(MeshRenderOptions options)
    {
        if (options.Size is < 16 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "--size must be between 16 and 4096.");
        }
        if (!float.IsFinite(options.Azimuth) || !float.IsFinite(options.Elevation))
        {
            throw new ArgumentException("--azimuth and --elevation must be finite numbers.", nameof(options));
        }
        if (!string.IsNullOrWhiteSpace(options.Preset) && !options.ObjectReview)
        {
            throw new ArgumentException("Unknown --preset; supported: object-review.", nameof(options));
        }
        if (!File.Exists(options.Input))
        {
            throw new FileNotFoundException("Input must be one existing original mesh file.", options.Input);
        }
        foreach (var path in new[] { options.TexturePath, options.DdxPath, options.DdmTexturePath })
        {
            if (path is not null && !File.Exists(path) && !Directory.Exists(path))
            {
                throw new FileNotFoundException("Texture companion path does not exist.", path);
            }
        }
    }
}

/// <summary>One immutable static capture request; source companions use the existing mesh import policy.</summary>
internal sealed record MeshRenderOptions(string Input, string? Output, int Size, float Azimuth,
    float Elevation, string? Preset, string? TexturePath, string? DdxPath, string? DdmTexturePath)
{
    internal bool ObjectReview => string.Equals(Preset, "object-review", StringComparison.OrdinalIgnoreCase);
}
