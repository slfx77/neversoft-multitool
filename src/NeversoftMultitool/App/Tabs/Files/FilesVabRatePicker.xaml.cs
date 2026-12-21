// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml.Controls;

namespace NeversoftMultitool;

/// <summary>The output sample rates for a VAB bank, shared by preview and extraction.</summary>
public sealed partial class FilesVabRatePicker : UserControl
{
    private string _captionKey = "UI.VABRate";

    /// <summary>Creates the picker with the bank's authored sample rate selected.</summary>
    public FilesVabRatePicker() => InitializeComponent();

    /// <summary>The localized rate label for this preview or extraction control.</summary>
    public string CaptionKey
    {
        get => _captionKey;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            _captionKey = value;
            LiveText.SetKeys(Rate, $"Header={value};AutomationProperties.Name={value}");
        }
    }

    /// <summary>The selected override, or zero to use each sample's authored rate.</summary>
    internal int SampleRate => Rate.SelectedIndex switch
    {
        1 => 11_025,
        2 => 22_050,
        3 => 44_100,
        _ => 0
    };

    /// <summary>Raised when the selected rate changes.</summary>
    internal event SelectionChangedEventHandler SampleRateChanged
    {
        add => Rate.SelectionChanged += value;
        remove => Rate.SelectionChanged -= value;
    }
}
