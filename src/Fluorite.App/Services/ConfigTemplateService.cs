using System.Text;
using Fluorite.App.ViewModels;
using Fluorite.App.Views;
using Fluorite.Core;
using Fluorite.Core.Instances;
using Fluorite.Core.Settings;
using Microsoft.UI.Xaml.Controls;

namespace Fluorite.App.Services;

public sealed class ConfigTemplateAppliedEventArgs(bool launcherChanged, IReadOnlyList<string> updatedInstanceIds, bool restartRequired) : EventArgs
{
    public bool LauncherChanged { get; } = launcherChanged;
    public IReadOnlyList<string> UpdatedInstanceIds { get; } = updatedInstanceIds;
    public bool RestartRequired { get; } = restartRequired;
}

/// <summary>
/// UI workflow for opening, previewing (with clean diff), confirming, applying, and exporting
/// Fluorite config templates (<c>.flconfig</c>). Never applies changes without explicit user confirmation.
/// </summary>
public sealed class ConfigTemplateService(
    SettingsService settings,
    InstanceRegistry registry,
    DeveloperService developer,
    DiscordService discord,
    OtherLaunchersService launchers)
{
    /// <summary>Raised on the UI thread after a config template has been confirmed and applied.</summary>
    public event EventHandler<ConfigTemplateAppliedEventArgs>? Applied;

    public static bool HasTemplateExtension(string? path) => ConfigTemplateEngine.HasExtension(path);

    /// <summary>Opens a file picker for a <c>.flconfig</c> (or <c>.json</c>) template and runs the confirm-and-apply flow.</summary>
    public async Task<bool> PickAndOpenAsync(GameInstance? preferredInstance = null)
    {
        if (Dialogs.Owner is not { } window)
            return false;

        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(window.AppWindow.Id)
        {
            SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.Downloads,
        };
        picker.FileTypeFilter.Add(ConfigTemplateEngine.FileExtension);
        picker.FileTypeFilter.Add(".json");
        if ((await picker.PickSingleFileAsync())?.Path is not { } path)
            return false;

        return await OpenFileAsync(path, preferredInstance);
    }

    /// <summary>Loads a template file, displays the clean diff confirmation dialog, and applies only on explicit confirmation.</summary>
    public async Task<bool> OpenFileAsync(string path, GameInstance? preferredInstance = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        ConfigTemplateDocument template;
        IReadOnlyList<string> warnings;
        try
        {
            (template, warnings) = await Task.Run(() => ConfigTemplateEngine.LoadFile(path));
        }
        catch (Exception ex) when (ex is ConfigTemplateException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("ConfigTemplate_ReadFailedTitle"), ex.Message);
            return false;
        }

        IReadOnlyList<GameInstance> instances = [];
        if (template.Instance is not null)
        {
            try
            {
                instances = (await registry.GetInstancesAsync())
                    .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                instances = [];
            }
        }

        var confirmed = await ConfigTemplateDialog.ShowConfirmAsync(
            template,
            warnings,
            path,
            settings.Current,
            instances,
            preferredInstance);

        if (confirmed is null)
            return false;

        return await ApplyConfirmedAsync(confirmed);
    }

    /// <summary>Exports current launcher and/or instance settings as a shareable <c>.flconfig</c> file.</summary>
    public async Task<string?> ExportAsync(GameInstance? preferredInstance = null)
    {
        if (Dialogs.Owner is not { } window)
            return null;

        IReadOnlyList<GameInstance> instances;
        try
        {
            instances = (await registry.GetInstancesAsync())
                .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            instances = [];
        }

        var choice = await ConfigTemplateDialog.ShowExportAsync(instances, preferredInstance);
        if (choice is null)
            return null;

        var document = ConfigTemplateEngine.CreateTemplate(
            launcher: choice.IncludeLauncher ? settings.Current : null,
            instance: choice.Instance?.Manifest.Settings,
            onlyNonDefaultLauncher: choice.OnlyNonDefaultLauncher,
            includeDeveloper: choice.IncludeDeveloper,
            name: choice.Name,
            description: choice.Description,
            author: choice.Author);

        var suggestedStem = FileNames.Safe(
            !string.IsNullOrWhiteSpace(choice.Name)
                ? choice.Name
                : choice.Instance is not null ? $"{choice.Instance.Name}-config" : "fluorite-config",
            "fluorite-config");

        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(window.AppWindow.Id)
        {
            SuggestedFileName = suggestedStem,
            DefaultFileExtension = ConfigTemplateEngine.FileExtension,
        };
        picker.FileTypeChoices.Add(Loc.Get("ConfigTemplate_FileType"), new List<string> { ConfigTemplateEngine.FileExtension });
        if ((await picker.PickSaveFileAsync())?.Path is not { } savePath)
            return null;

        try
        {
            var json = ConfigTemplateEngine.Serialize(document);
            await Task.Run(() => AtomicFile.WriteAllText(savePath, json, Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("ConfigTemplate_ExportFailedTitle"), ex.Message);
            return null;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{savePath}\"") { UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        return savePath;
    }

    private async Task<bool> ApplyConfirmedAsync(ConfigTemplateConfirmResult confirmed)
    {
        var plan = confirmed.Plan;
        var launcherChanged = false;
        var updatedInstanceIds = new List<string>();

        try
        {
            if (plan.LauncherPlan is { HasChanges: true, MergedLauncherSettings: { } mergedLauncher })
            {
                ConfigTemplateEngine.CopyInPlace(mergedLauncher, settings.Current);
                settings.Save();
                launcherChanged = true;
            }

            if (plan.InstancePlans.Count > 0)
            {
                var byId = confirmed.SelectedInstances.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var instPlan in plan.InstancePlans)
                {
                    if (!instPlan.HasChanges || instPlan.MergedInstanceSettings is null || instPlan.TargetId is null)
                        continue;
                    if (!byId.TryGetValue(instPlan.TargetId, out var instance))
                        continue;
                    ConfigTemplateEngine.CopyInPlace(instPlan.MergedInstanceSettings, instance.Manifest.Settings);
                    await registry.SaveAsync(instance);
                    updatedInstanceIds.Add(instance.Id);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("ConfigTemplate_ApplyFailedTitle"), ex.Message);
            return false;
        }

        if (launcherChanged)
            SyncLauncherRuntimeState(plan);

        Applied?.Invoke(this, new ConfigTemplateAppliedEventArgs(launcherChanged, updatedInstanceIds, plan.RequiresRestart));

        var count = plan.TotalChangeCount;
        var appliedMessage = count == 1
            ? Loc.Get("ConfigTemplate_AppliedMessageOne")
            : Loc.Format("ConfigTemplate_AppliedMessageMany", count);

        if (plan.RequiresRestart)
        {
            var restartResult = await Dialogs.ShowAsync(
                Loc.Get("ConfigTemplate_AppliedTitle"),
                Dialogs.Text(appliedMessage + "\n\n" + Loc.Get("ConfigTemplate_RestartPrompt")),
                primary: Loc.Get("Settings_RestartNow/Content"),
                close: Loc.Get("ConfigTemplate_RestartLater"));
            if (restartResult == ContentDialogResult.Primary && App.Window is { } window)
            {
                if (!App.Get<GameRunner>().HasUnreattachableActiveGames
                    || await Dialogs.ShowAsync(Loc.Get("Settings_RestartGameTitle"), Dialogs.Text(Loc.Get("Settings_RestartGameRunning")), Loc.Get("Settings_RestartAnyway")) == ContentDialogResult.Primary)
                {
                    await window.RestartApplicationAsync();
                }
            }
        }
        else
        {
            await Dialogs.ShowMessageAsync(Loc.Get("ConfigTemplate_AppliedTitle"), appliedMessage);
        }

        return true;
    }

    private void SyncLauncherRuntimeState(ConfigTemplatePlan plan)
    {
        var settingsVm = App.Get<SettingsViewModel>();
        settingsVm.SyncFromCurrent(markRestartRequired: plan.RequiresRestart);

        var devVm = App.Get<DeveloperOptionsViewModel>();
        devVm.SyncFromSettings();
        developer.ApplyAll();
        developer.NotifyChanged();

        App.Window?.ApplyTheme(StartupFlags.Current.Theme ?? settings.Current.Theme);
        _ = App.Window?.UpdateTrayAsync();
        discord.Update();

        if (plan.LauncherPlan is { } lp)
        {
            if (lp.Changes.Any(c => c.KeyPath.Equals("externalRoots", StringComparison.OrdinalIgnoreCase)))
                launchers.NotifyRootsChanged();
            if (lp.Changes.Any(c => c.KeyPath.StartsWith("shortcut", StringComparison.OrdinalIgnoreCase)
                || c.KeyPath.Equals("iconColor", StringComparison.OrdinalIgnoreCase)))
                _ = settingsVm.RefreshShortcutIconPreviewAsync();
            if (lp.Changes.Any(c => c.KeyPath.Equals("rememberSessions", StringComparison.OrdinalIgnoreCase))
                && !settings.Current.RememberSessions)
                App.Get<GameRunner>().CleanupOnOptOut();
        }
    }
}
