using System.Globalization;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Observes one real console status while retaining the exact command output for assertions.</summary>
/// <param name="status">The exact visible substring that marks the selected reporting boundary.</param>
/// <param name="observe">The action invoked once from the matching write.</param>
internal sealed class RetainedWadCommandWriter(string status, Action observe) : StringWriter(CultureInfo.InvariantCulture)
{
    /// <summary>Whether actual output reached the selected reporting boundary.</summary>
    internal bool Triggered { get; private set; }

    /// <summary>Captures a character before checking the accumulated status.</summary>
    /// <param name="value">The character emitted by the console.</param>
    public override void Write(char value)
    {
        base.Write(value);
        ObserveStatus();
    }

    /// <summary>Captures a string before checking the accumulated status.</summary>
    /// <param name="value">The text emitted by the console.</param>
    public override void Write(string? value)
    {
        base.Write(value);
        ObserveStatus();
    }

    /// <summary>Captures a span before checking the accumulated status.</summary>
    /// <param name="buffer">The text emitted by the console.</param>
    public override void Write(ReadOnlySpan<char> buffer)
    {
        base.Write(buffer);
        ObserveStatus();
    }

    /// <summary>Captures an array slice before checking the accumulated status.</summary>
    /// <param name="buffer">The text buffer emitted by the console.</param>
    /// <param name="index">The first character to retain.</param>
    /// <param name="count">The number of characters to retain.</param>
    public override void Write(char[] buffer, int index, int count)
    {
        base.Write(buffer, index, count);
        ObserveStatus();
    }

    /// <summary>Runs the observer once after its exact status has been captured.</summary>
    private void ObserveStatus()
    {
        if (!Triggered && ToString().Contains(status, StringComparison.Ordinal))
        {
            Triggered = true;
            observe();
        }
    }
}
