// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.CLI;

/// <summary>The checked request of one viewer-timing run: its files, output, timed span and window size.</summary>
/// <remarks>
///     Every file is measured in the same phases, in this order: a first adoption, a second adoption of the same
///     file in the same view, a steady orbit, a fly phase, and an idle phase. Each phase writes one JSON line.
/// </remarks>
internal sealed class ViewerTimingPlan
{
    /// <summary>The first adoption of a file in the view.</summary>
    /// <remarks>Only the run's first adoption is cold for the process; an adoption row's processCold says which.</remarks>
    internal const string AdoptionCold = "adoption-cold";

    /// <summary>The same file adopted again in the same view.</summary>
    internal const string AdoptionWarm = "adoption-warm";

    /// <summary>A steady camera turn with one recorded input after each composition tick.</summary>
    internal const string Orbit = "orbit";

    /// <summary>Programmatic fly motion; skipped while Shared has no entry for it.</summary>
    internal const string Fly = "fly";

    /// <summary>The view left alone, with no input.</summary>
    internal const string Idle = "idle";

    /// <summary>The view call the orbit's inputs go through, written to its row as inputEntry.</summary>
    /// <remarks>
    ///     A pointer drag commits through the camera input's own camera setter instead, which keeps the input bound;
    ///     Shared has no public camera-only entry equal to it, so the orbit's latency is not a drag's latency.
    /// </remarks>
    internal const string OrbitInputEntry = "NativeSceneView.SetAppearance";

    /// <summary>The owner's frame-rate floor, in frames per second.</summary>
    internal const double MinimumFramesPerSecond = 60;

    /// <summary>The shortest and longest timed span accepted for one phase, in seconds.</summary>
    internal const double MinimumSeconds = 1;

    /// <inheritdoc cref="MinimumSeconds" />
    internal const double MaximumSeconds = 600;

    /// <summary>The smallest and largest window client size accepted, in physical pixels.</summary>
    internal const int MinimumDimension = 64;

    /// <inheritdoc cref="MinimumDimension" />
    internal const int MaximumDimension = 7680;

    /// <summary>Why the fly phase writes a skipped row.</summary>
    internal const string FlySkipReason =
        "Shared has no programmatic camera-motion entry: fly and walk move only from held keys on a focused " +
        "NativeSceneCameraInput, through its private motion timer, and NativeScenePresenter keeps that input private. " +
        "Missing entry: a public held-motion or move call on NativeSceneCameraInput or NativeSceneView.";

    /// <summary>The phases of every file, in the order they run and write.</summary>
    internal static IReadOnlyList<string> Phases { get; } = [AdoptionCold, AdoptionWarm, Orbit, Fly, Idle];

    /// <summary>The time allowed to open the window and its device before the first file.</summary>
    internal static TimeSpan StartupAllowance { get; } = TimeSpan.FromSeconds(60);

    /// <summary>The time allowed for one adoption, NMT preparation included.</summary>
    internal static TimeSpan AdoptionAllowance { get; } = TimeSpan.FromSeconds(90);

    /// <summary>The pause before a timed phase starts, so the previous phase's last frames stay out of it.</summary>
    internal static TimeSpan Settle { get; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How long past its span a timed phase may wait for the composition tick that ends it.</summary>
    /// <remarks>A phase that gets no tick in that time fails on its own instead of at the run's deadline.</remarks>
    internal static TimeSpan TickAllowance { get; } = TimeSpan.FromSeconds(10);

    /// <summary>How long past the deadline the process may still run before it is ended without its window.</summary>
    internal static TimeSpan WatchdogGrace { get; } = TimeSpan.FromSeconds(30);

    private ViewerTimingPlan(IReadOnlyList<string> files, string jsonPath, double seconds, int width, int height)
    {
        Files = files;
        JsonPath = jsonPath;
        Seconds = seconds;
        Width = width;
        Height = height;
    }

    /// <summary>Gets the full paths of the files to measure, in the order given.</summary>
    internal IReadOnlyList<string> Files { get; }

    /// <summary>Gets the full path of the JSON-lines output.</summary>
    internal string JsonPath { get; }

    /// <summary>Gets the length of each timed phase, in seconds.</summary>
    internal double Seconds { get; }

    /// <summary>Gets the window's client width in physical pixels.</summary>
    internal int Width { get; }

    /// <summary>Gets the window's client height in physical pixels.</summary>
    internal int Height { get; }

    /// <summary>Gets the rows a complete run writes: one per file and phase.</summary>
    internal int ExpectedRows => Files.Count * Phases.Count;

    /// <summary>Gets the time after which the run stops and its window closes, whatever it was doing.</summary>
    /// <remarks>
    ///     The startup allowance, then for each file two adoption allowances and, for each timed phase, one settle,
    ///     its span and one tick allowance. A skipped phase is counted as if it ran, so the deadline is never earlier
    ///     than the sum of the phases' own limits.
    /// </remarks>
    internal TimeSpan Deadline
    {
        get
        {
            var timedPhases = Phases.Count(IsTimed);
            var perFile = AdoptionAllowance * 2 + (Settle + TimedPhaseLimit) * timedPhases;
            return StartupAllowance + perFile * Files.Count;
        }
    }

    /// <summary>Gets the longest a timed phase may run once it waits for ticks: its span and one tick allowance.</summary>
    internal TimeSpan TimedPhaseLimit => TimeSpan.FromSeconds(Seconds) + TickAllowance;

    /// <summary>Tells a phase that runs for <see cref="Seconds" /> from an adoption, which runs until it presents.</summary>
    /// <param name="phase">One of <see cref="Phases" />.</param>
    /// <returns>True for the orbit, fly and idle phases.</returns>
    internal static bool IsTimed(string phase) => phase is Orbit or Fly or Idle;

    /// <summary>Gives the planned span a phase's row reports: <see cref="Seconds" /> when timed, otherwise zero.</summary>
    /// <param name="phase">One of <see cref="Phases" />.</param>
    /// <returns>The row's seconds value.</returns>
    internal double SecondsFor(string phase) => IsTimed(phase) ? Seconds : 0;

    /// <summary>Gives the process exit code for a finished run.</summary>
    /// <param name="writtenRows">Measurement and skipped rows written; failure rows are not counted.</param>
    /// <param name="failed">Whether any phase failed or the run stopped early.</param>
    /// <returns>Zero only when every phase of every file wrote its row and nothing failed; otherwise one.</returns>
    internal int ExitCode(int writtenRows, bool failed) => !failed && writtenRows == ExpectedRows ? 0 : 1;

    /// <summary>Checks the parsed command values and resolves every path.</summary>
    /// <param name="files">The files to measure; each must exist.</param>
    /// <param name="jsonPath">The output path; it may not be a folder or one of the files.</param>
    /// <param name="seconds">The span of each timed phase.</param>
    /// <param name="width">The window's client width in physical pixels.</param>
    /// <param name="height">The window's client height in physical pixels.</param>
    /// <returns>The checked plan.</returns>
    /// <exception cref="ArgumentException">A value is missing or out of range; the message says which.</exception>
    internal static ViewerTimingPlan Create(IReadOnlyList<string> files, string jsonPath, double seconds, int width,
        int height)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
        {
            throw new ArgumentException(CliHelp.Format("CLI.Console.ViewerTiming.FileMissing", string.Empty),
                nameof(files));
        }

        var resolved = new List<string>(files.Count);
        foreach (var file in files)
        {
            var path = string.IsNullOrWhiteSpace(file) ? string.Empty : Path.GetFullPath(file);
            if (path.Length == 0 || !File.Exists(path))
            {
                throw new ArgumentException(CliHelp.Format("CLI.Console.ViewerTiming.FileMissing", file), nameof(files));
            }

            resolved.Add(path);
        }

        if (!double.IsFinite(seconds) || seconds < MinimumSeconds || seconds > MaximumSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds,
                CliHelp.Get("CLI.Console.ViewerTiming.SecondsRange"));
        }

        if (width is < MinimumDimension or > MaximumDimension || height is < MinimumDimension or > MaximumDimension)
        {
            throw new ArgumentOutOfRangeException(width < MinimumDimension || width > MaximumDimension
                ? nameof(width)
                : nameof(height), CliHelp.Get("CLI.Console.ViewerTiming.SizeRange"));
        }

        var output = string.IsNullOrWhiteSpace(jsonPath) ? string.Empty : Path.GetFullPath(jsonPath);
        if (output.Length == 0 || Directory.Exists(output) ||
            resolved.Exists(path => string.Equals(path, output, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(CliHelp.Format("CLI.Console.ViewerTiming.OutputInvalid", jsonPath),
                nameof(jsonPath));
        }

        return new ViewerTimingPlan(resolved.AsReadOnly(), output, seconds, width, height);
    }
}
