// SPDX-License-Identifier: 0BSD

using System.Buffers;
using System.Text;
using System.Text.Json;

namespace NeversoftMultitool.CLI;

/// <summary>One scene adoption, from the presenter's request to the scene's first presented frame.</summary>
/// <param name="RequestIdentity">The view's identity for the adopted request.</param>
/// <param name="Ordinal">The 1-based count of the view's completed adoptions.</param>
/// <param name="ProcessCold">
///     Whether this is the run's first adoption, the only one that starts with no compiled shader and no pipeline in
///     the process. A later file's first adoption is cold for that file only.
/// </param>
/// <param name="AdmissionMilliseconds">The presenter's own work before it hands the scene to the view.</param>
/// <param name="RetirementMilliseconds">Retiring the previously shown scene.</param>
/// <param name="PreparationMilliseconds">CPU scene preparation on a worker.</param>
/// <param name="FramingMilliseconds">Camera framing and the wait for layout.</param>
/// <param name="LoadMilliseconds">Mounting the native viewport until its device resources start.</param>
/// <param name="DeviceResourcesMilliseconds">Shader compilation, pipeline states, buffers and texture uploads.</param>
/// <param name="FirstFrameMilliseconds">Surface creation and the first frame through its present.</param>
/// <param name="TotalMilliseconds">The sum of the phases.</param>
/// <param name="ShaderCompilations">Shader programs compiled during renderer initialization.</param>
/// <param name="ShaderCacheHits">Shader requests answered from the process-wide cache.</param>
/// <param name="PipelinesCreated">Pipeline states created on the device's pipeline library.</param>
/// <param name="PipelinesReused">Pipeline states reused from the device's pipeline library.</param>
/// <param name="NmtPreparationMilliseconds">
///     NMT's own parse, adapter and material admission before the presenter's request, which the Models tab also
///     runs before it asks the presenter.
/// </param>
internal readonly record struct ViewerTimingAdoption(
    long RequestIdentity,
    long Ordinal,
    bool ProcessCold,
    double AdmissionMilliseconds,
    double RetirementMilliseconds,
    double PreparationMilliseconds,
    double FramingMilliseconds,
    double LoadMilliseconds,
    double DeviceResourcesMilliseconds,
    double FirstFrameMilliseconds,
    double TotalMilliseconds,
    long ShaderCompilations,
    long ShaderCacheHits,
    long PipelinesCreated,
    long PipelinesReused,
    double NmtPreparationMilliseconds);

/// <summary>One timed phase's frame statistics, read once at its end.</summary>
/// <param name="Playing">
///     Whether the document's clock was playing when the phase opened and when it closed, so the view asked for a
///     frame on every tick whatever the phase sent.
/// </param>
/// <param name="Frames">Frames presented in the phase.</param>
/// <param name="CompositionTicks">
///     Composition ticks the UI thread received in the phase. The view presents at most one frame a tick and its
///     frame callback runs inside the tick, so a slow frame lowers this count as well.
/// </param>
/// <param name="ElapsedSeconds">The phase's measured span, from the tick that opened it to the tick that closed it.</param>
/// <param name="FramesPerSecond">Frames presented per second over the span.</param>
/// <param name="FrameAverageMilliseconds">The mean frame interval.</param>
/// <param name="FrameMaximumMilliseconds">The longest frame interval.</param>
/// <param name="StallCount">Intervals that reached the 400 ms stall threshold.</param>
/// <param name="CallbackAverageMilliseconds">The mean frame callback.</param>
/// <param name="CallbackMaximumMilliseconds">The longest frame callback.</param>
/// <param name="RenderAverageMilliseconds">The mean whole-renderer frame.</param>
/// <param name="UpdateAndRecordAverageMilliseconds">The mean renderer work outside the frame-slot wait and present.</param>
/// <param name="PresentAverageMilliseconds">The mean native present call; diagnostic only.</param>
/// <param name="FenceWaitAverageMilliseconds">The mean frame-slot wait; diagnostic only.</param>
/// <param name="InputEntry">The view call the phase's inputs went through, or null when the phase sends none.</param>
/// <param name="InputsRecorded">Inputs the phase recorded, each asking for one frame; zero when the phase sends none.</param>
/// <param name="InputLatencyCount">Frames that showed a recorded input.</param>
/// <param name="InputLatencyAverageMilliseconds">The mean input-to-present latency.</param>
/// <param name="InputLatencyMaximumMilliseconds">The longest input-to-present latency.</param>
/// <param name="LastDrawCount">The newest frame's draws, or null when no frame was kept or the renderer did not count.</param>
/// <param name="ViewportWidth">The presented surface width in physical pixels.</param>
/// <param name="ViewportHeight">The presented surface height in physical pixels.</param>
internal readonly record struct ViewerTimingFrames(
    bool Playing,
    long Frames,
    long CompositionTicks,
    double ElapsedSeconds,
    double FramesPerSecond,
    double FrameAverageMilliseconds,
    double FrameMaximumMilliseconds,
    long StallCount,
    double CallbackAverageMilliseconds,
    double CallbackMaximumMilliseconds,
    double RenderAverageMilliseconds,
    double UpdateAndRecordAverageMilliseconds,
    double PresentAverageMilliseconds,
    double FenceWaitAverageMilliseconds,
    string? InputEntry,
    long InputsRecorded,
    long InputLatencyCount,
    double InputLatencyAverageMilliseconds,
    double InputLatencyMaximumMilliseconds,
    int? LastDrawCount,
    int ViewportWidth,
    int ViewportHeight)
{
    /// <summary>Counts the interval still open when the phase was read, for a phase that asked for frames throughout.</summary>
    /// <param name="openMilliseconds">
    ///     The time from the phase's newest present, or from its start without one, to the read.
    /// </param>
    /// <param name="stallMilliseconds">The interval at and above which a frame counts as a stall.</param>
    /// <returns>
    ///     These statistics with one more stall and the longest interval raised to the open one when the open interval
    ///     is a stall; otherwise these statistics unchanged.
    /// </returns>
    /// <remarks>
    ///     The statistics count a stall only when the late frame presents. A frame that is still awaited when the
    ///     phase ends, or a phase that presented no frame at all, would otherwise report no stall.
    /// </remarks>
    internal ViewerTimingFrames WithOpenInterval(double openMilliseconds, double stallMilliseconds)
    {
        if (openMilliseconds >= stallMilliseconds)
        {
            return this with
            {
                StallCount = StallCount + 1,
                FrameMaximumMilliseconds = FrameMaximumMilliseconds >= openMilliseconds
                    ? FrameMaximumMilliseconds
                    : openMilliseconds
            };
        }

        return this;
    }
}

/// <summary>Writes viewer-timing rows as single-line JSON objects with a fixed field order.</summary>
/// <remarks>
///     Every row starts with file, phase and seconds. Field names follow BMT's frame-profile rows where the meaning
///     is the same (frames, elapsedSeconds, fpsAverage, frameAvgMs, frameMaxMs, presentAvgMs, fenceWaitAvgMs,
///     viewportWidth, viewportHeight) and are plain camelCase otherwise. A value that is not finite is written as null.
/// </remarks>
internal static class ViewerTimingRows
{
    /// <summary>Writes an adoption row.</summary>
    /// <param name="file">The measured file's full path.</param>
    /// <param name="phase">The adoption phase name.</param>
    /// <param name="adoption">The adoption's phases and counts.</param>
    /// <returns>One JSON object without a line break.</returns>
    internal static string Adoption(string file, string phase, ViewerTimingAdoption adoption) =>
        Write(file, phase, 0, writer =>
        {
            writer.WriteNumber("requestIdentity", adoption.RequestIdentity);
            writer.WriteNumber("ordinal", adoption.Ordinal);
            writer.WriteBoolean("processCold", adoption.ProcessCold);
            Number(writer, "admissionMs", adoption.AdmissionMilliseconds);
            Number(writer, "retirementMs", adoption.RetirementMilliseconds);
            Number(writer, "preparationMs", adoption.PreparationMilliseconds);
            Number(writer, "framingMs", adoption.FramingMilliseconds);
            Number(writer, "loadMs", adoption.LoadMilliseconds);
            Number(writer, "deviceResourcesMs", adoption.DeviceResourcesMilliseconds);
            Number(writer, "firstFrameMs", adoption.FirstFrameMilliseconds);
            Number(writer, "totalMs", adoption.TotalMilliseconds);
            writer.WriteNumber("shaderCompilations", adoption.ShaderCompilations);
            writer.WriteNumber("shaderCacheHits", adoption.ShaderCacheHits);
            writer.WriteNumber("pipelinesCreated", adoption.PipelinesCreated);
            writer.WriteNumber("pipelinesReused", adoption.PipelinesReused);
            Number(writer, "nmtPreparationMs", adoption.NmtPreparationMilliseconds);
        });

    /// <summary>Writes a timed phase's row.</summary>
    /// <param name="file">The measured file's full path.</param>
    /// <param name="phase">The timed phase name.</param>
    /// <param name="seconds">The planned span of the phase.</param>
    /// <param name="frames">The statistics read at the end of the phase.</param>
    /// <param name="judgeFrameRate">
    ///     Whether frames were asked for throughout, so the average frame rate is held to the 60 FPS floor; when false
    ///     meetsFrameRate is null. The verdict compares the same rounded value the row prints as fpsAverage.
    /// </param>
    /// <returns>One JSON object without a line break.</returns>
    /// <remarks>
    ///     The verdict is the owner's rule as written and makes no allowance for the display: the view presents at most
    ///     one frame a composition tick, so on a display of 60 Hz or less a view that presents on every tick sits on or
    ///     under the floor. Frames equal to compositionTicks says the view presented on every tick it got.
    /// </remarks>
    internal static string Frames(string file, string phase, double seconds, ViewerTimingFrames frames,
        bool judgeFrameRate) =>
        Write(file, phase, seconds, writer =>
        {
            writer.WriteBoolean("playing", frames.Playing);
            writer.WriteNumber("frames", frames.Frames);
            writer.WriteNumber("compositionTicks", frames.CompositionTicks);
            Number(writer, "elapsedSeconds", frames.ElapsedSeconds);
            Number(writer, "fpsAverage", frames.FramesPerSecond);
            Number(writer, "frameAvgMs", frames.FrameAverageMilliseconds);
            Number(writer, "frameMaxMs", frames.FrameMaximumMilliseconds);
            writer.WriteNumber("stallCount", frames.StallCount);
            Number(writer, "callbackAvgMs", frames.CallbackAverageMilliseconds);
            Number(writer, "callbackMaxMs", frames.CallbackMaximumMilliseconds);
            Number(writer, "renderAvgMs", frames.RenderAverageMilliseconds);
            Number(writer, "updateAndRecordAvgMs", frames.UpdateAndRecordAverageMilliseconds);
            Number(writer, "presentAvgMs", frames.PresentAverageMilliseconds);
            Number(writer, "fenceWaitAvgMs", frames.FenceWaitAverageMilliseconds);
            writer.WriteString("inputEntry", frames.InputEntry);
            writer.WriteNumber("inputsRecorded", frames.InputsRecorded);
            writer.WriteNumber("inputLatencyCount", frames.InputLatencyCount);
            Number(writer, "inputLatencyAvgMs", frames.InputLatencyAverageMilliseconds);
            Number(writer, "inputLatencyMaxMs", frames.InputLatencyMaximumMilliseconds);
            if (frames.LastDrawCount is { } draws)
            {
                writer.WriteNumber("lastDrawCount", draws);
            }
            else
            {
                writer.WriteNull("lastDrawCount");
            }

            writer.WriteNumber("viewportWidth", frames.ViewportWidth);
            writer.WriteNumber("viewportHeight", frames.ViewportHeight);
            if (judgeFrameRate)
            {
                writer.WriteBoolean("meetsFrameRate",
                    Round(frames.FramesPerSecond) >= ViewerTimingPlan.MinimumFramesPerSecond);
            }
            else
            {
                writer.WriteNull("meetsFrameRate");
            }

            writer.WriteBoolean("stallFree", frames.StallCount == 0);
        });

    /// <summary>Writes the row of a phase that did not run, naming why.</summary>
    /// <param name="file">The measured file's full path.</param>
    /// <param name="phase">The skipped phase name.</param>
    /// <param name="seconds">The planned span of the phase.</param>
    /// <param name="reason">Why the phase could not run.</param>
    /// <returns>One JSON object without a line break.</returns>
    internal static string Skipped(string file, string phase, double seconds, string reason) =>
        Write(file, phase, seconds, writer =>
        {
            writer.WriteBoolean("skipped", true);
            writer.WriteString("reason", reason);
        });

    /// <summary>Writes the row of the phase that failed and stopped the run.</summary>
    /// <param name="file">The measured file's full path.</param>
    /// <param name="phase">The phase that was running.</param>
    /// <param name="seconds">The planned span of the phase.</param>
    /// <param name="failure">The failure's type and message.</param>
    /// <returns>One JSON object without a line break.</returns>
    internal static string Failure(string file, string phase, double seconds, string failure) =>
        Write(file, phase, seconds, writer =>
        {
            writer.WriteBoolean("failed", true);
            writer.WriteString("failure", failure);
        });

    /// <summary>Names a failure for its row and the console: its type, then its message.</summary>
    /// <param name="failure">The failure that stopped the run.</param>
    /// <returns>The failure's description on one line.</returns>
    internal static string Describe(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return $"{failure.GetType().Name}: {failure.Message.ReplaceLineEndings(" ")}";
    }

    /// <summary>Writes the fields every row shares, then the row's own fields.</summary>
    private static string Write(string file, string phase, double seconds, Action<Utf8JsonWriter> fields)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(phase);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("file", file);
            writer.WriteString("phase", phase);
            Number(writer, "seconds", seconds);
            fields(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Writes a value rounded to three decimals, or null when it is not finite.</summary>
    private static void Number(Utf8JsonWriter writer, string name, double value)
    {
        if (double.IsFinite(value))
        {
            writer.WriteNumber(name, Round(value));
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    /// <summary>Rounds a value to the three decimals a row prints.</summary>
    private static double Round(double value) => Math.Round(value, 3);
}
