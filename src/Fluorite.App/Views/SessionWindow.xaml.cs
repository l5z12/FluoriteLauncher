using System.Runtime.InteropServices;
using Fluorite.App.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Fluorite.App.Views;

/// <summary>
/// A session in a window of its own (Settings › Open a game's log, or "Open in window"): its log in view beside the
/// game, or beside another copy's. One window per session; asking again brings it up.
/// </summary>
public sealed partial class SessionWindow : Window
{
    private static readonly Dictionary<string, SessionWindow> s_open = [];

    private readonly RunningGame _game;
    private readonly SettingsService _settings = App.Get<SettingsService>();

    private SessionWindow(RunningGame game, ElementTheme theme)
    {
        InitializeComponent();
        _game = game;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        Root.RequestedTheme = theme;
        View.Show(game, inWindow: true);
        View.MovedToLauncher += (_, _) => CloseWithDialog();
        ShowTitle();
        game.PropertyChanged += Game_PropertyChanged;
        Place();

        // Ctrl+W closes it, as a tab would; Ctrl+F searches the log, as in the launcher.
        var close = new KeyboardAccelerator { Key = Windows.System.VirtualKey.W, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        close.Invoked += (_, args) =>
        {
            args.Handled = true;
            CloseWithDialog();
        };
        Root.KeyboardAccelerators.Add(close);
        var find = new KeyboardAccelerator { Key = Windows.System.VirtualKey.F, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        find.Invoked += (_, args) =>
        {
            if (Dialogs.IsOpenOver(this))
                return;
            args.Handled = View.FocusSearch();
        };
        Root.KeyboardAccelerators.Add(find);
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        Activated += (_, args) =>
        {
            // Upload, save diagnostics, fix mods: their dialogs and pickers open over the window they were asked from,
            // while it's the one in use; once it's left, over the launcher.
            if (args.WindowActivationState != WindowActivationState.Deactivated)
                Dialogs.SetOwner(this);
            else
                Dialogs.ForgetOwner(this);
        };
        AppWindow.Closing += (_, _) => Dialogs.CloseOver(this); // Its close button.
        Closed += OnClosed;
    }

    /// <summary>Closed, and the dialog over it (as cancelled): else it would never finish, and hold up every dialog after it.</summary>
    private void CloseWithDialog()
    {
        Dialogs.CloseOver(this);
        Close();
    }

    /// <summary>The session's window: made, or brought up when it's open already.</summary>
    public static void Open(RunningGame game, ElementTheme theme)
    {
        if (!s_open.TryGetValue(game.Id, out var window))
        {
            window = new SessionWindow(game, theme);
            s_open[game.Id] = window;
        }
        window.BringToFront();
    }

    public static bool IsOpen(RunningGame game) => s_open.ContainsKey(game.Id);

    /// <summary>Ids of sessions currently open in their own windows, to restore on the next start.</summary>
    public static IReadOnlyList<string> OpenSessionIds() => s_open.Keys.ToList();

    /// <summary>
    /// Its game has closed (Settings › Close the log window when the game closes). Not while a dialog is open over it:
    /// that may be another launch's question, which closing would cancel.
    /// </summary>
    public static void CloseFor(RunningGame game)
    {
        if (s_open.TryGetValue(game.Id, out var window) && !Dialogs.IsOpenOver(window))
            window.Close();
    }

    /// <summary>The launcher is closing: they'd keep it running, with nothing to go back to.</summary>
    public static void CloseAll()
    {
        foreach (var window in s_open.Values.ToList())
            window.CloseWithDialog();
    }

    /// <summary>Settings › Theme: every window follows.</summary>
    public static void ApplyTheme(ElementTheme theme)
    {
        foreach (var window in s_open.Values)
            window.Root.RequestedTheme = theme;
    }

    private nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private void BringToFront()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p)
            p.Restore();
        Activate();
        SetForegroundWindow(Hwnd);
    }

    private void Game_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RunningGame.Title))
            ShowTitle();
    }

    /// <summary>"Survival — Alex", in its title bar and on the taskbar.</summary>
    private void ShowTitle()
    {
        Title = _game.Title;
        TitleText.Text = _game.Title;
    }

    private double Scale => GetDpiForWindow(Hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;

    /// <summary>
    /// As big as the last one was closed, centred over the launcher (each one more a step down and to the right, so
    /// two don't hide each other), inside the screen.
    /// </summary>
    private void Place()
    {
        var scale = Scale;
        var main = App.Window?.AppWindow;
        var area = DisplayArea.GetFromWindowId(main?.Id ?? AppWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        var w = Math.Min((int)(_settings.Current.LogWindowWidth * scale), work.Width);
        var h = Math.Min((int)(_settings.Current.LogWindowHeight * scale), work.Height);
        var step = (int)(32 * scale) * (s_open.Count % 6);
        // A minimized launcher is "visible" far off screen: centred on the screen then.
        var (cx, cy) = main is { IsVisible: true } && main.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized }
            ? (main.Position.X + main.Size.Width / 2, main.Position.Y + main.Size.Height / 2)
            : (work.X + work.Width / 2, work.Y + work.Height / 2);
        var x = Math.Clamp(cx - w / 2 + step, work.X, work.X + work.Width - w);
        var y = Math.Clamp(cy - h / 2 + step, work.Y, work.Y + work.Height - h);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, w, h));
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        s_open.Remove(_game.Id);
        _game.PropertyChanged -= Game_PropertyChanged;
        View.Release();
        Dialogs.ForgetOwner(this);
        // The next one opens at this size.
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
        {
            var scale = Scale;
            _settings.Current.LogWindowWidth = Math.Max(480, (int)Math.Round(AppWindow.Size.Width / scale));
            _settings.Current.LogWindowHeight = Math.Max(320, (int)Math.Round(AppWindow.Size.Height / scale));
            _settings.Save();
        }
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);
}
