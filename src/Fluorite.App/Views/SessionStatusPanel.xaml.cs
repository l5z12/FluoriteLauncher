using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Fluorite.App.Views;

/// <summary>A session's launch as it goes (status, progress, the file downloading), then why it crashed, if it did.</summary>
public sealed partial class SessionStatusPanel : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(SessionViewModel), typeof(SessionStatusPanel),
        new PropertyMetadata(null, (d, _) => ((SessionStatusPanel)d).Bindings?.Update()));

    public SessionStatusPanel()
    {
        InitializeComponent();
    }

    public SessionViewModel? ViewModel
    {
        get => (SessionViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    /// <summary>The page or window is gone: the game's updates mustn't reach controls no longer on screen.</summary>
    public void Release() => Bindings.StopTracking();

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        var dp = new DataPackage();
        dp.SetText(vm.LogAsText());
        Clipboard.SetContent(dp);
        CopiedFeedback.Show(sender as FrameworkElement, CopyLogIcon);
    }
}
