// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool;

/// <summary>Borrows the existing Explore source admission without owning its session or native pickers.</summary>
internal interface IExploreSourceActions
{
    /// <summary>Admits a complete picker, source adoption and optional selected-file continuation on the window thread.</summary>
    /// <param name="choose">Chooses an application-classified source, or returns null on dismissal.</param>
    /// <param name="afterOpen">Uses only the successfully adopted snapshot while the owner retains a source lease.</param>
    /// <param name="reportFailure">Optional original workflow reporting, invoked before admission ends.</param>
    /// <returns>Completion after the action and reporting settle; competing or retiring requests do not run.</returns>
    /// <exception cref="ArgumentNullException">The chooser is null.</exception>
    /// <exception cref="InvalidOperationException">The caller is outside the owning window thread.</exception>
    Task RunAsync(Func<Task<ExploreSourceRequest?>> choose,
        Func<BrowserSnapshot, Task>? afterOpen = null, Action<Exception>? reportFailure = null);
}
