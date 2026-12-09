// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool;

/// <summary>
///     The member providers of Files as one: a file that several claim (a GBA or GBC cart, which holds pictures and
///     music) lists the members of each, in the order the providers are given, so its pictures come before its sounds.
/// </summary>
/// <remarks>Each provider's members keep their own media, so each previews on its own surface.</remarks>
internal sealed class FilesMemberProviders : IBrowseMemberProvider
{
    private readonly IBrowseMemberProvider[] _providers;

    /// <summary>Joins the providers in the order their members are listed.</summary>
    /// <param name="providers">The providers.</param>
    /// <exception cref="ArgumentException">A provider is null.</exception>
    internal FilesMemberProviders(params IBrowseMemberProvider[] providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        if (Array.Exists(providers, static provider => provider is null))
        {
            throw new ArgumentException("Member providers cannot be null.", nameof(providers));
        }

        _providers = providers;
    }

    /// <summary>Whether any provider claims the file.</summary>
    /// <param name="fileName">The file's name.</param>
    /// <param name="media">The media the name rules claim.</param>
    /// <returns>True when one of them lists its members.</returns>
    public bool Claims(string fileName, BrowseMedia media) =>
        Array.Exists(_providers, provider => provider.Claims(fileName, media));

    /// <summary>The members of every provider that claims the file, one provider after another.</summary>
    /// <param name="request">The container node and its bytes.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    /// <returns>The members. A provider that cannot read the file adds none while another provider lists it.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public IReadOnlyList<BrowseMemberRow> List(BrowseMemberRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var claiming = Array.FindAll(_providers,
            provider => provider.Claims(request.Container.Name, request.Container.Media));
        if (claiming.Length == 1)
        {
            return claiming[0].List(request, cancellationToken);
        }

        List<BrowseMemberRow> members = [];
        Exception? failure = null;
        foreach (var provider in claiming)
        {
            try
            {
                members.AddRange(provider.List(request, cancellationToken));
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // A cart whose music cannot be read still lists its pictures.
                Trace.TraceWarning("A member listing of {0} failed: {1}", request.Container.Path, error.Message);
                failure ??= error;
            }
        }

        if (members.Count == 0 && failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return members;
    }
}
