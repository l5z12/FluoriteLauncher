using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Fluorite.Auth.Accounts;
using Fluorite.Core.Instances;
using Microsoft.UI.Xaml.Controls;

namespace Fluorite.App.Views;

/// <summary>
/// "Launch as": one entry per account, filled each time the menu opens so it always matches the Accounts page.
/// The account a plain Play would use (the instance's default, else the selected one) is checked.
/// </summary>
internal static class LaunchAsMenu
{
    /// <summary>The accounts these games play as.</summary>
    public static IReadOnlySet<string> PlayingAs(IEnumerable<RunningGame> games) =>
        games.Select(g => g.AccountId).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <param name="playing">Accounts already in game (in a copy of the instance): marked, as a server lets each in once.</param>
    public static async Task FillAsync(IList<MenuFlyoutItemBase> items, GameInstance instance, Action<string> launch, IReadOnlySet<string>? playing = null)
    {
        var service = App.Get<AccountService>();
        var accounts = await service.GetAccountsAsync();
        var preferred = instance.Manifest.Settings.DefaultAccountId is { } id && accounts.Any(a => a.Id == id)
            ? id
            : (await service.GetSelectedAsync())?.Id;

        items.Clear();
        foreach (var account in accounts)
        {
            var item = new MenuFlyoutItem
            {
                // "Steve  ·  Microsoft", then "in game" (a copy of the instance plays as it) and "sign in again".
                Text = string.Join("  ·  ", new[]
                {
                    account.PlayerName,
                    AccountItem.KindOf(account),
                    playing?.Contains(account.Id) == true ? Loc.Get("LaunchAs_Playing") : null,
                    account.NeedsSignIn ? Loc.Get("LaunchAs_SignInAgain") : null,
                }.OfType<string>()),
                Icon = account.Id == preferred ? new FontIcon { Glyph = "" } : null,
            };
            var accountId = account.Id;
            item.Click += (_, _) => launch(accountId);
            items.Add(item);
        }
        if (accounts.Count == 0)
            items.Add(new MenuFlyoutItem { Text = Loc.Get("Menu_NoAccounts"), IsEnabled = false });

        items.Add(new MenuFlyoutSeparator());
        var manage = new MenuFlyoutItem { Text = Loc.Get("Menu_ManageAccounts"), Icon = new FontIcon { Glyph = "" } };
        manage.Click += (_, _) => App.Window?.NavigateTo("Accounts");
        items.Add(manage);
    }

    /// <summary>
    /// An instance card's context menu as it opens (its entries' Tag is the card's item): while nothing runs, Play and
    /// "Launch as"; once a copy runs, Play is off and "Launch another copy" and "Launch another as" stand in, so a
    /// second copy is only ever started by asking for one. Entries are found by AutomationId: Play, LaunchAs,
    /// LaunchAnother.
    /// </summary>
    public static async Task PrepareCardMenuAsync(object? flyout, Action<InstanceItem, string?> play, Action<InstanceItem, string?> another)
    {
        if (flyout is not MenuFlyout menu || menu.Items.FirstOrDefault(e => e.Tag is InstanceItem) is not { Tag: InstanceItem item })
            return;
        var active = App.Get<GameRunner>().Active(item.Instance);
        item.IsRunning = active.Count > 0; // The card may not have heard its game end (or another start it).
        MenuFlyoutSubItem? launchAs = null;
        foreach (var entry in menu.Items)
        {
            switch (Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(entry))
            {
                case "Play":
                    entry.IsEnabled = !item.IsRunning;
                    break;
                case "LaunchAnother":
                    entry.Visibility = item.IsRunning ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
                    break;
                case "LaunchAs" when entry is MenuFlyoutSubItem sub:
                    sub.Text = Loc.Get(item.IsRunning ? "Menu_LaunchAnotherAs" : "Menu_LaunchAs/Text");
                    launchAs = sub;
                    break;
            }
        }
        if (launchAs is null)
            return;
        if (item.IsRunning)
            await FillAsync(launchAs.Items, item.Instance, accountId => another(item, accountId), PlayingAs(active));
        else
            await FillAsync(launchAs.Items, item.Instance, accountId => play(item, accountId));
    }
}
