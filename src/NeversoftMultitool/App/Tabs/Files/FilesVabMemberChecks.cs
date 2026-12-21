// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

/// <summary>Independent WAV member choices for the checked VAB banks of the current Files source.</summary>
internal sealed class FilesVabMemberChecks(FrameworkElement section, StackPanel panel, Action changed) : IAsyncDisposable
{
    private readonly Dictionary<BrowseNode, Bank> _banks = new(ReferenceEqualityComparer.Instance);
    private readonly List<Bank> _visible = [];
    private readonly HashSet<Task> _loads = [];
    private readonly RetainedAsyncDisposal _retained = new();
    private BrowseTree? _tree;
    private FilesAudioRows? _rows;
    private bool _disposed;

    internal bool CanExtract => _visible.All(static bank => !bank.Failed && bank.Loading is null &&
        (bank.Members is null || bank.Members.Count > bank.Excluded.Count));

    /// <summary>Shows only checked banks while WAV conversion is enabled. The original checks are never modified.</summary>
    internal void Show(BrowseTree? tree, FilesAudioRows? rows, IReadOnlyList<BrowseNode> files, bool convert)
    {
        if (_disposed)
        {
            return;
        }

        if (!ReferenceEquals(_tree, tree))
        {
            CancelBanks();
            _banks.Clear();
            _tree = tree;
        }

        _rows = rows;
        BrowseNode[] wanted = convert && tree is not null && rows is { } admissionRows
            ? files.Where(file => (file.Origin is SourceEntryOrigin or ArchiveEntryOrigin) &&
                (file.Name.EndsWith(".vab", StringComparison.OrdinalIgnoreCase) ||
                 admissionRows.TryFind(file, out var admitted, out _) && admitted?.AudioFormat == "VAB")).ToArray()
            : [];
        var wantedNodes = wanted.ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var bank in _visible.Where(bank => !wantedNodes.Contains(bank.Node)))
        {
            bank.Loading?.Cancel();
        }

        _visible.Clear();
        panel.Children.Clear();
        foreach (var node in wanted)
        {
            if (!_banks.TryGetValue(node, out var bank))
            {
                bank = CreateBank(node);
                _banks.Add(node, bank);
            }

            _visible.Add(bank);
            panel.Children.Add(bank.Expander);
            if (bank.Expander.IsExpanded)
            {
                StartLoad(bank);
            }
        }

        section.Visibility = _visible.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Freezes only explicit subsets; an unreviewed or fully selected bank uses the existing whole-bank route.</summary>
    internal IReadOnlyDictionary<BrowseNode, IReadOnlySet<VabMemberIdentity>> Capture()
    {
        var result = new Dictionary<BrowseNode, IReadOnlySet<VabMemberIdentity>>(ReferenceEqualityComparer.Instance);
        foreach (var bank in _visible)
        {
            if (bank.Members is { } members && bank.Excluded.Count > 0)
            {
                result.Add(bank.Node, members.Where(member => !bank.Excluded.Contains(member.Key))
                    .Select(static member => member.Key).ToHashSet());
            }
        }

        return result;
    }

    /// <summary>Cancels member listing before the source retires, and retries failed input retirement.</summary>
    internal async Task ResetAsync()
    {
        CancelBanks();
        _visible.Clear();
        _banks.Clear();
        _tree = null;
        _rows = null;
        panel.Children.Clear();
        section.Visibility = Visibility.Collapsed;
        await Task.WhenAll(_loads.ToArray());
        await _retained.RetryFailedAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await ResetAsync();
    }

    private void CancelBanks()
    {
        foreach (var bank in _banks.Values)
        {
            bank.Loading?.Cancel();
        }
    }

    private Bank CreateBank(BrowseNode node)
    {
        var header = new TextBlock { Text = node.Path, TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        LiveText.Bind(status, TextBlock.TextProperty, "Files.Audio.AllMembers");
        var selectAll = new Button { Visibility = Visibility.Collapsed };
        LiveText.Bind(selectAll, ContentControl.ContentProperty, "Files.Audio.SelectAllMembers");
        var members = new StackPanel { Spacing = 2 };
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(status);
        content.Children.Add(selectAll);
        content.Children.Add(members);
        var expander = new Expander
        {
            Header = header,
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetAutomationId(expander, "Files.Extraction.Audio.Bank." + node.Path);
        var bank = new Bank(node, expander, header, status, selectAll, members);
        expander.Expanding += (_, _) => StartLoad(bank);
        selectAll.Click += (_, _) =>
        {
            bank.Excluded.Clear();
            foreach (var box in bank.MemberPanel.Children.OfType<CheckBox>())
            {
                box.IsChecked = true;
            }

            UpdateCount(bank);
        };
        return bank;
    }

    private void StartLoad(Bank bank)
    {
        if (_disposed || bank.Members is not null || bank.Loading is not null || !_visible.Contains(bank) ||
            _tree is not { } tree || tree.Snapshot.CancellationToken.IsCancellationRequested || _rows is not { } rows)
        {
            return;
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(tree.Snapshot.CancellationToken);
        bank.Loading = cts;
        bank.Failed = false;
        LiveText.Bind(bank.Status, TextBlock.TextProperty, "Files.Audio.ReadMembers");
        changed();
        var load = LoadAsync(bank, tree, rows, cts);
        _loads.Add(load);
        _ = ObserveLoadAsync(load);
    }

    private async Task ObserveLoadAsync(Task load)
    {
        try { await load; }
        finally { _loads.Remove(load); }
    }

    private async Task LoadAsync(Bank bank, BrowseTree tree, FilesAudioRows rows, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            await _retained.RetryFailedAsync();
            token.ThrowIfCancellationRequested();
            var members = await ReadAsync(bank.Node, tree, rows, token);
            if (token.IsCancellationRequested || _disposed || !_visible.Contains(bank) || !ReferenceEquals(tree, _tree))
            {
                return;
            }

            var choices = members.Select(static sample => new Member(AudioMemberProvider.NameOf(sample),
                new VabMemberIdentity(sample.SampleIndex, sample.CueSheet?.RelativePath, sample.CueIndex))).ToArray();
            if (choices.Select(static member => member.Key).Distinct().Count() != choices.Length)
            {
                throw new InvalidDataException("The bank lists ambiguous member identities");
            }

            bank.Members = choices;
            foreach (var member in bank.Members)
            {
                var box = new CheckBox { MinWidth = 0, Content = member.Name, IsChecked = !bank.Excluded.Contains(member.Key) };
                box.Click += (_, _) =>
                {
                    if (box.IsChecked == true) bank.Excluded.Remove(member.Key);
                    else bank.Excluded.Add(member.Key);
                    UpdateCount(bank);
                };
                bank.MemberPanel.Children.Add(box);
            }

            bank.SelectAll.Visibility = bank.Members.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            UpdateCount(bank);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.TraceError("VAB member selection could not read {0}: {1}", bank.Node.Path, error);
            if (!_disposed && !token.IsCancellationRequested && _visible.Contains(bank))
            {
                bank.Failed = true;
                LiveText.Bind(bank.Status, TextBlock.TextProperty, "Files.Audio.BankMembersFailed", error.Message);
            }
        }
        finally
        {
            bank.Loading = null;
            cts.Dispose();
            if (token.IsCancellationRequested && !_disposed && _visible.Contains(bank) &&
                bank.Expander.IsExpanded && !tree.Snapshot.CancellationToken.IsCancellationRequested)
            {
                StartLoad(bank);
            }

            if (!_disposed)
            {
                changed();
            }
        }
    }

    private async Task<IReadOnlyList<AudioSampleEntry>> ReadAsync(BrowseNode node, BrowseTree tree, FilesAudioRows rows,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var lease = BrowseAssetSources.AcquireLease(node, tree) ??
            throw new InvalidOperationException("The bank's original source is no longer available");
        IAsyncDisposable release = lease;
        try
        {
            return await Task.Run(() =>
            {
                var admission = rows.Admit(node, tree, token);
                if (admission?.Entry is not { AudioFormat: "VAB" } bank)
                {
                    throw new InvalidDataException(admission?.Refusal ?? "The file is not an admitted VAB bank");
                }

                return bank.CachedChildren ?? bank.CacheChildren(AudioConverterTabOperations.EnumerateChildren(bank, token));
            }, token);
        }
        catch (Exception error) when (AudioSourceInput.GetRetirement(error) is { } cursor)
        {
            release = new MediaInputOwner(cursor, lease);
            throw;
        }
        finally
        {
            await _retained.Own(release)!.DisposeAsync();
        }
    }

    private void UpdateCount(Bank bank)
    {
        var total = bank.Members?.Count ?? 0;
        var selected = total - bank.Excluded.Count;
        LiveText.Bind(bank.Header, TextBlock.TextProperty, "Files.Audio.BankName", bank.Node.Path, total);
        if (selected == 0)
        {
            LiveText.Bind(bank.Status, TextBlock.TextProperty, "Files.Audio.NoMembersSelected");
        }
        else
        {
            LiveText.Bind(bank.Status, TextBlock.TextProperty, "Files.Audio.MemberCount", selected, total);
        }

        changed();
    }

    private sealed record Member(string Name, VabMemberIdentity Key);

    private sealed record Bank(BrowseNode Node, Expander Expander, TextBlock Header, TextBlock Status, Button SelectAll,
        StackPanel MemberPanel)
    {
        internal IReadOnlyList<Member>? Members { get; set; }
        internal HashSet<VabMemberIdentity> Excluded { get; } = [];
        internal CancellationTokenSource? Loading { get; set; }
        internal bool Failed { get; set; }
    }
}
