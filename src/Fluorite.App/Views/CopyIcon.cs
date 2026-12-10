using Fluorite.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Fluorite.App.Views;

/// <summary>
/// A copy icon (<c>&#xE8C8;</c>) that briefly swaps to a success checkmark (<c>&#xE73E;</c>) on <see cref="Flash"/>
/// without touching the idle icon's glyph or foreground bindings. When <see cref="Glyph"/> is bound to a non-copy
/// action, <see cref="Flash"/> leaves it alone.
/// </summary>
public sealed partial class CopyIcon : UserControl
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(CopyIcon),
        new PropertyMetadata(CopiedFeedback.CopyGlyph, static (d, e) => ((CopyIcon)d).OnGlyphChanged(e.NewValue as string)));

    private readonly FontIcon _idle = new() { Glyph = CopiedFeedback.CopyGlyph };
    private readonly FontIcon _done = new()
    {
        Glyph = CopiedFeedback.SuccessGlyph,
        Style = (Style)Application.Current.Resources["CopySuccessIconStyle"],
        Visibility = Visibility.Collapsed,
    };

    private DispatcherQueueTimer? _timer;
    private TypedEventHandler<DispatcherQueueTimer, object>? _onTick;

    public CopyIcon()
    {
        IsTabStop = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        SyncFontSize();
        RegisterPropertyChangedCallback(FontSizeProperty, static (d, _) => ((CopyIcon)d).SyncFontSize());
        Content = new Grid { Children = { _idle, _done } };
        Unloaded += (_, _) => Reset();
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// <summary>Swaps to a green checkmark briefly if this icon is currently showing the copy glyph.</summary>
    public void Flash()
    {
        if (XamlRoot is null || Glyph != CopiedFeedback.CopyGlyph)
            return;
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Start();
            return;
        }
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = CopiedFeedback.Duration;
        timer.IsRepeating = false;
        TypedEventHandler<DispatcherQueueTimer, object> onTick = (_, _) => Reset();
        timer.Tick += onTick;
        (_timer, _onTick) = (timer, onTick);
        _idle.Opacity = 0;
        _done.Visibility = Visibility.Visible;
        timer.Start();
    }

    /// <summary>Restores the idle icon immediately (e.g. when the preview moves on to another item).</summary>
    public void Reset()
    {
        if (_timer is { } timer)
        {
            timer.Stop();
            if (_onTick is { } onTick)
                timer.Tick -= onTick;
            (_timer, _onTick) = (null, null);
        }
        _idle.Opacity = 1;
        _done.Visibility = Visibility.Collapsed;
    }

    private void OnGlyphChanged(string? glyph)
    {
        _idle.Glyph = glyph ?? "";
        if (glyph != CopiedFeedback.CopyGlyph)
            Reset();
    }

    private void SyncFontSize()
    {
        _idle.FontSize = FontSize;
        _done.FontSize = FontSize;
    }
}
