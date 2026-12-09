// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Globalization;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The one-line reason Explore's status bar gives when a source cannot be opened, refreshed or cleaned up. A raw
///     exception message can name no cause on that line: Shared's folder source reports a missing folder with only its
///     path ("Explore could not open the source: C:\...\Folder"), and a message that is blank or starts with a line
///     break (WinRT text often begins with "\r\n") shows nothing after the colon. A missing source therefore says "...
///     was not found", any other failure gives its first non-blank line, and a failure without text gives its type
///     and HRESULT; the whole exception is traced.
/// </summary>
internal static class ExploreSourceFailure
{
    /// <summary>The catalog key of a source that could not be opened, with its reason.</summary>
    internal const string OpenKey = "Status.SourceOpen";

    /// <summary>The catalog key of a source that is gone, with its path.</summary>
    internal const string NotFoundKey = "Status.SourceNotFound";

    private static readonly char[] LineBreaks = ['\r', '\n'];

    /// <summary>The status line for a failure to open or refresh a source.</summary>
    /// <param name="exception">The failure.</param>
    /// <param name="path">The source's path as requested, or null when it is not known.</param>
    /// <returns>
    ///     <see cref="NotFoundKey" /> with the missing path for a folder, file or drive that is gone (the exception's
    ///     file name, else a fully qualified message, else the requested path); otherwise <see cref="OpenKey" /> with
    ///     <see cref="Reason" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">The exception is null.</exception>
    internal static (string Key, object?[] Arguments) Describe(Exception exception, string? path)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is DirectoryNotFoundException or FileNotFoundException or DriveNotFoundException)
        {
            var missing = (exception as FileNotFoundException)?.FileName;
            if (string.IsNullOrWhiteSpace(missing) && FirstLine(exception.Message) is { } line &&
                Path.IsPathFullyQualified(line))
            {
                missing = line;
            }

            if (string.IsNullOrWhiteSpace(missing))
            {
                missing = path;
            }

            if (!string.IsNullOrWhiteSpace(missing))
            {
                return (NotFoundKey, [missing]);
            }
        }

        return (OpenKey, [Reason(exception)]);
    }

    /// <summary>
    ///     A failure's reason on one line: the first non-blank line of its message; for an aggregate without text of
    ///     its own, its inner reasons joined with "; "; for a failure without text, its type name and HRESULT.
    /// </summary>
    /// <param name="exception">The failure.</param>
    /// <returns>The reason, never blank.</returns>
    /// <exception cref="ArgumentNullException">The exception is null.</exception>
    internal static string Reason(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is AggregateException { InnerExceptions.Count: > 0 } aggregate && HasNoOwnText(aggregate))
        {
            return string.Join("; ", aggregate.InnerExceptions.Select(Reason).Distinct(StringComparer.Ordinal));
        }

        return FirstLine(exception.Message) ?? string.Format(CultureInfo.InvariantCulture, "{0} (0x{1:X8})",
            exception.GetType().Name, exception.HResult);
    }

    /// <summary>Traces the whole failure, then sets the status line <see cref="Describe" /> gives.</summary>
    /// <param name="setStatus">Sets a catalog status with its arguments.</param>
    /// <param name="exception">The failure.</param>
    /// <param name="path">The source's path as requested, or null.</param>
    /// <exception cref="ArgumentNullException">The status setter or the exception is null.</exception>
    internal static void Report(Action<string, object?[]> setStatus, Exception exception, string? path)
    {
        ArgumentNullException.ThrowIfNull(setStatus);
        ArgumentNullException.ThrowIfNull(exception);
        Trace.TraceError("Explore could not open {0}: {1}", path ?? "the source", exception);
        var (key, arguments) = Describe(exception, path);
        setStatus(key, arguments);
    }

    /// <summary>The first line of a text that holds more than white space, trimmed.</summary>
    /// <param name="text">The text, or null.</param>
    /// <returns>The line, or null when there is none.</returns>
    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        foreach (var line in text.Split(LineBreaks, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                return line.Trim();
            }
        }

        return null;
    }

    /// <summary>
    ///     Whether an aggregate was made without text of its own: its message is then only its inner messages, each in
    ///     parentheses, as .NET appends them.
    /// </summary>
    /// <param name="aggregate">An aggregate with inner failures.</param>
    /// <returns>True when nothing else is left of its message.</returns>
    private static bool HasNoOwnText(AggregateException aggregate)
    {
        var rest = aggregate.Message;
        foreach (var inner in aggregate.InnerExceptions)
        {
            rest = rest.Replace("(" + inner.Message + ")", string.Empty, StringComparison.Ordinal);
        }

        return string.IsNullOrWhiteSpace(rest);
    }
}
