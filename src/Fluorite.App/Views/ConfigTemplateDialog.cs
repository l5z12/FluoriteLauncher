using CommunityToolkit.WinUI.Controls;
using Fluorite.App.Services;
using Fluorite.Core.Instances;
using Fluorite.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Fluorite.App.Views;

/// <summary>Result of the user confirming a config template diff preview.</summary>
public sealed record ConfigTemplateConfirmResult(ConfigTemplatePlan Plan, IReadOnlyList<GameInstance> SelectedInstances);

/// <summary>Result of the export config template dialog.</summary>
public sealed record ConfigTemplateExportChoice(
    string? Name,
    string? Description,
    string? Author,
    bool IncludeLauncher,
    bool OnlyNonDefaultLauncher,
    bool IncludeDeveloper,
    GameInstance? Instance);

/// <summary>
/// Confirmation diff dialog and export dialog for Fluorite config templates (<c>.flconfig</c>).
/// Applying a template always requires explicit user confirmation after reviewing the clean diff.
/// </summary>
public static class ConfigTemplateDialog
{
    private static readonly FontFamily s_mono = new("Cascadia Mono, Consolas");

    public static async Task<ConfigTemplateConfirmResult?> ShowConfirmAsync(
        ConfigTemplateDocument template,
        IReadOnlyList<string> parseWarnings,
        string sourcePath,
        LauncherSettings currentLauncher,
        IReadOnlyList<GameInstance> availableInstances,
        GameInstance? preferredInstance)
    {
        var rootPanel = new StackPanel { Spacing = 12, MinWidth = 600, MaxWidth = 680 };

        // ── Template metadata header ─────────────────────────────────────
        var displayName = !string.IsNullOrWhiteSpace(template.Name)
            ? template.Name
            : Path.GetFileNameWithoutExtension(sourcePath);

        var metaPanel = new StackPanel { Spacing = 4 };
        var nameBlock = new TextBlock
        {
            Text = displayName,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(nameBlock, displayName);
        metaPanel.Children.Add(nameBlock);

        if (!string.IsNullOrWhiteSpace(template.Author))
        {
            // HorizontalAlignment.Left keeps the Unverified pill snug beside short names, while the 1*/Auto grid
            // guarantees a huge author string trims with an ellipsis and can never push the pill off-screen.
            var authorRow = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
            authorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            authorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var authorLabel = Loc.Format("ConfigTemplate_ByAuthor", template.Author);
            var authorText = new TextBlock
            {
                Text = authorLabel,
                Foreground = Brush("TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTipService.SetToolTip(authorText, authorLabel);
            authorRow.Children.Add(authorText);

            var unverifiedBadge = Pill(
                Loc.Get("ConfigTemplate_AuthorUnverified"),
                "SystemFillColorNeutralBackgroundBrush",
                "TextFillColorSecondaryBrush");
            unverifiedBadge.VerticalAlignment = VerticalAlignment.Center;
            ToolTipService.SetToolTip(unverifiedBadge, Loc.Get("ConfigTemplate_AuthorUnverifiedTip"));
            Grid.SetColumn(unverifiedBadge, 1);
            authorRow.Children.Add(unverifiedBadge);

            metaPanel.Children.Add(authorRow);
        }

        if (!string.IsNullOrWhiteSpace(template.Description))
        {
            var descBlock = new TextBlock
            {
                Text = template.Description,
                Foreground = Brush("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTipService.SetToolTip(descBlock, template.Description);
            metaPanel.Children.Add(descBlock);
        }

        var fileName = Path.GetFileName(sourcePath);
        var fileBlock = new TextBlock
        {
            Text = fileName,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = Brush("TextFillColorTertiaryBrush"),
            FontFamily = s_mono,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(fileBlock, sourcePath);
        metaPanel.Children.Add(fileBlock);

        rootPanel.Children.Add(new Border
        {
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            Child = metaPanel,
        });

        // ── Dynamic InfoBars ─────────────────────────────────────────────
        var sensitiveBar = new InfoBar
        {
            Severity = InfoBarSeverity.Warning,
            IsClosable = false,
            Title = Loc.Get("ConfigTemplate_SensitiveTitle"),
            Message = Loc.Get("ConfigTemplate_SensitiveMessage"),
            IsOpen = false,
            Visibility = Visibility.Collapsed,
        };
        var warningsBar = new InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            IsClosable = false,
            Title = Loc.Get("ConfigTemplate_UnknownKeysTitle"),
            IsOpen = false,
            Visibility = Visibility.Collapsed,
        };
        var restartBar = new InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            IsClosable = false,
            Message = Loc.Get("ConfigTemplate_RestartNote"),
            IsOpen = false,
            Visibility = Visibility.Collapsed,
        };
        rootPanel.Children.Add(sensitiveBar);
        rootPanel.Children.Add(warningsBar);
        rootPanel.Children.Add(restartBar);

        // ── Instance target selector (only when template has an instance patch) ──
        var instanceCheckboxes = new List<(GameInstance Instance, CheckBox Box)>();
        HyperlinkButton? selectAllBtn = null;
        HyperlinkButton? clearBtn = null;
        var suppressSelectionRefresh = false;

        if (template.Instance is not null)
        {
            var targetSection = new StackPanel { Spacing = 6 };
            var targetHeader = new Grid();
            targetHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            targetHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            targetHeader.Children.Add(new TextBlock
            {
                Text = Loc.Get("ConfigTemplate_TargetInstances"),
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                VerticalAlignment = VerticalAlignment.Center,
            });

            if (availableInstances.Count > 1)
            {
                var quickButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                selectAllBtn = new HyperlinkButton { Content = Loc.Get("ConfigTemplate_SelectAll"), Padding = new Thickness(6, 2, 6, 2) };
                clearBtn = new HyperlinkButton { Content = Loc.Get("ConfigTemplate_SelectNone"), Padding = new Thickness(6, 2, 6, 2) };
                quickButtons.Children.Add(selectAllBtn);
                quickButtons.Children.Add(clearBtn);
                Grid.SetColumn(quickButtons, 1);
                targetHeader.Children.Add(quickButtons);
            }
            targetSection.Children.Add(targetHeader);

            if (availableInstances.Count == 0)
            {
                targetSection.Children.Add(Dialogs.Text(Loc.Get("ConfigTemplate_NoInstances"), secondary: true));
            }
            else
            {
                var listPanel = new StackPanel { Spacing = 2 };
                foreach (var inst in availableInstances)
                {
                    var isChecked = (preferredInstance is not null && string.Equals(inst.Id, preferredInstance.Id, StringComparison.OrdinalIgnoreCase))
                        || (preferredInstance is null && availableInstances.Count == 1);
                    var version = ViewModels.InstanceItem.DescribeVersion(inst.Manifest);
                    var label = string.IsNullOrEmpty(version) ? inst.Name : $"{inst.Name} ({version})";
                    var cb = new CheckBox
                    {
                        Content = label,
                        IsChecked = isChecked,
                        MinHeight = 28,
                    };
                    instanceCheckboxes.Add((inst, cb));
                    listPanel.Children.Add(cb);
                }

                targetSection.Children.Add(new Border
                {
                    Background = Brush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = Brush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 6, 10, 6),
                    Child = new ScrollViewer
                    {
                        MaxHeight = 132,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = listPanel,
                    },
                });
            }

            rootPanel.Children.Add(targetSection);
        }

        // ── Diff header & view switcher (Changes | JSON diff) ────────────
        var diffHeader = new Grid();
        diffHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        diffHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var summaryText = new TextBlock
        {
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        diffHeader.Children.Add(summaryText);

        var modeSwitcher = new Segmented { SelectedIndex = 0 };
        modeSwitcher.Items.Add(new SegmentedItem { Content = Loc.Get("ConfigTemplate_ViewChanges") });
        modeSwitcher.Items.Add(new SegmentedItem { Content = Loc.Get("ConfigTemplate_ViewJsonDiff") });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(modeSwitcher, Loc.Get("ConfigTemplate_ViewModeA11y"));
        Grid.SetColumn(modeSwitcher, 1);
        diffHeader.Children.Add(modeSwitcher);
        rootPanel.Children.Add(diffHeader);

        // ── Diff content container ───────────────────────────────────────
        var fieldsPanel = new StackPanel { Spacing = 8 };
        var fieldsScroll = new ScrollViewer
        {
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 12, 0),
            Content = fieldsPanel,
        };

        var jsonDiffBlock = new RichTextBlock
        {
            FontFamily = s_mono,
            FontSize = 12,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.NoWrap,
        };
        var jsonDiffBorder = new Border
        {
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            Visibility = Visibility.Collapsed,
            Child = new ScrollViewer
            {
                MaxHeight = 320,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = jsonDiffBlock,
            },
        };

        var emptyStateText = new TextBlock
        {
            Foreground = Brush("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 8),
            Visibility = Visibility.Collapsed,
        };

        rootPanel.Children.Add(emptyStateText);
        rootPanel.Children.Add(fieldsScroll);
        rootPanel.Children.Add(jsonDiffBorder);

        var dialog = Dialogs.Create(
            Loc.Get("ConfigTemplate_ConfirmTitle"),
            Dialogs.Scroll(rootPanel, 580),
            primary: Loc.Get("ConfigTemplate_Apply"),
            close: Loc.Get("Common_CancelLabel"));
        // Safety-first: default focus on Cancel so accidental Enter never applies an external config.
        dialog.DefaultButton = ContentDialogButton.Close;
        dialog.Resources["ContentDialogMaxWidth"] = 780d;
        Dialogs.FocusCloseOnOpen(dialog);

        ConfigTemplatePlan? currentPlan = null;
        IReadOnlyList<GameInstance> currentSelected = [];

        void UpdateViewVisibility()
        {
            var hasChanges = currentPlan is { HasChanges: true };
            if (!hasChanges)
            {
                emptyStateText.Visibility = Visibility.Visible;
                fieldsScroll.Visibility = Visibility.Collapsed;
                jsonDiffBorder.Visibility = Visibility.Collapsed;
                return;
            }
            emptyStateText.Visibility = Visibility.Collapsed;
            var showJson = modeSwitcher.SelectedIndex == 1;
            fieldsScroll.Visibility = showJson ? Visibility.Collapsed : Visibility.Visible;
            jsonDiffBorder.Visibility = showJson ? Visibility.Visible : Visibility.Collapsed;
        }

        void Rebuild()
        {
            var selected = instanceCheckboxes
                .Where(x => x.Box.IsChecked == true)
                .Select(x => x.Instance)
                .ToList();
            currentSelected = selected;

            var targetInputs = selected
                .Select(i => (i.Id, i.Name, i.Manifest.Settings))
                .ToList();

            currentPlan = ConfigTemplateEngine.BuildPlan(template, currentLauncher, targetInputs, sourcePath, parseWarnings);

            // Update InfoBars
            sensitiveBar.IsOpen = currentPlan.HasSensitiveChanges;
            sensitiveBar.Visibility = currentPlan.HasSensitiveChanges ? Visibility.Visible : Visibility.Collapsed;

            var hasWarnings = currentPlan.Warnings.Count > 0;
            warningsBar.IsOpen = hasWarnings;
            warningsBar.Visibility = hasWarnings ? Visibility.Visible : Visibility.Collapsed;
            if (hasWarnings)
                warningsBar.Message = Loc.Format("ConfigTemplate_UnknownKeysMessage", string.Join(", ", currentPlan.Warnings));

            restartBar.IsOpen = currentPlan.RequiresRestart;
            restartBar.Visibility = currentPlan.RequiresRestart ? Visibility.Visible : Visibility.Collapsed;

            // Update summary & primary button
            var total = currentPlan.TotalChangeCount;
            if (total == 0)
            {
                var needsInstancePick = template.Launcher is null && template.Instance is not null && selected.Count == 0 && availableInstances.Count > 0;
                summaryText.Text = Loc.Get(needsInstancePick ? "ConfigTemplate_PickInstanceSummary" : "ConfigTemplate_NoChangesSummary");
                emptyStateText.Text = Loc.Get(needsInstancePick ? "ConfigTemplate_PickInstanceHint" : "ConfigTemplate_NoChangesHint");
                dialog.PrimaryButtonText = Loc.Get("ConfigTemplate_Apply");
                dialog.IsPrimaryButtonEnabled = false;
            }
            else
            {
                summaryText.Text = total == 1
                    ? Loc.Get("ConfigTemplate_ChangeCountOne")
                    : Loc.Format("ConfigTemplate_ChangeCountMany", total);
                dialog.PrimaryButtonText = total == 1
                    ? Loc.Get("ConfigTemplate_ApplyOne")
                    : Loc.Format("ConfigTemplate_ApplyMany", total);
                dialog.IsPrimaryButtonEnabled = true;
            }

            // Render field-by-field diff
            fieldsPanel.Children.Clear();
            if (currentPlan.LauncherPlan is { HasChanges: true } lp)
            {
                var regular = lp.Changes.Where(c => c.Section != "developer").ToList();
                var dev = lp.Changes.Where(c => c.Section == "developer").ToList();
                if (regular.Count > 0)
                    AddDiffGroup(fieldsPanel, Loc.Get("ConfigTemplate_SectionLauncher"), regular, isInstance: false);
                if (dev.Count > 0)
                    AddDiffGroup(fieldsPanel, Loc.Get("ConfigTemplate_SectionDeveloper"), dev, isInstance: false);
            }
            foreach (var ip in currentPlan.InstancePlans)
            {
                if (ip.HasChanges)
                    AddDiffGroup(fieldsPanel, Loc.Format("ConfigTemplate_SectionInstance", ip.TargetName), ip.Changes, isInstance: true);
            }

            // Render unified JSON diff
            RenderUnifiedDiff(jsonDiffBlock, currentPlan.CombinedUnifiedDiff);
            UpdateViewVisibility();
        }

        if (selectAllBtn is not null)
        {
            selectAllBtn.Click += (_, _) =>
            {
                suppressSelectionRefresh = true;
                foreach (var (_, cb) in instanceCheckboxes)
                    cb.IsChecked = true;
                suppressSelectionRefresh = false;
                Rebuild();
            };
        }
        if (clearBtn is not null)
        {
            clearBtn.Click += (_, _) =>
            {
                suppressSelectionRefresh = true;
                foreach (var (_, cb) in instanceCheckboxes)
                    cb.IsChecked = false;
                suppressSelectionRefresh = false;
                Rebuild();
            };
        }
        foreach (var (_, cb) in instanceCheckboxes)
        {
            cb.Checked += (_, _) => { if (!suppressSelectionRefresh) Rebuild(); };
            cb.Unchecked += (_, _) => { if (!suppressSelectionRefresh) Rebuild(); };
        }

        modeSwitcher.SelectionChanged += (_, _) => UpdateViewVisibility();
        Rebuild();

        var result = await Dialogs.ShowAsync(dialog);
        return result == ContentDialogResult.Primary && currentPlan is { HasChanges: true }
            ? new ConfigTemplateConfirmResult(currentPlan, currentSelected)
            : null;
    }

    public static async Task<ConfigTemplateExportChoice?> ShowExportAsync(
        IReadOnlyList<GameInstance> instances,
        GameInstance? preferredInstance)
    {
        var panel = new StackPanel { Spacing = 10, MinWidth = 460 };
        panel.Children.Add(Dialogs.Text(Loc.Get("ConfigTemplate_ExportHint"), secondary: true));

        var nameBox = new TextBox
        {
            Header = Loc.Get("ConfigTemplate_FieldName"),
            PlaceholderText = Loc.Get("ConfigTemplate_FieldNamePlaceholder"),
            Text = preferredInstance?.Name ?? "",
            MaxLength = 100,
        };
        var descBox = new TextBox
        {
            Header = Loc.Get("ConfigTemplate_FieldDescription"),
            PlaceholderText = Loc.Get("ConfigTemplate_FieldDescriptionPlaceholder"),
            MaxLength = 240,
        };
        var authorBox = new TextBox
        {
            Header = Loc.Get("ConfigTemplate_FieldAuthor"),
            PlaceholderText = Loc.Get("ConfigTemplate_FieldAuthorPlaceholder"),
            MaxLength = 80,
        };
        panel.Children.Add(nameBox);
        panel.Children.Add(descBox);
        panel.Children.Add(authorBox);

        var includeLauncher = new CheckBox
        {
            Content = Loc.Get("ConfigTemplate_ExportIncludeLauncher"),
            IsChecked = preferredInstance is null,
        };
        var onlyNonDefault = new CheckBox
        {
            Content = Loc.Get("ConfigTemplate_ExportOnlyChanged"),
            IsChecked = true,
            Margin = new Thickness(24, 0, 0, 0),
        };
        var includeDeveloper = new CheckBox
        {
            Content = Loc.Get("ConfigTemplate_ExportIncludeDeveloper"),
            IsChecked = false,
            Margin = new Thickness(24, 0, 0, 0),
        };

        var includeInstance = new CheckBox
        {
            Content = Loc.Get("ConfigTemplate_ExportIncludeInstance"),
            IsChecked = preferredInstance is not null,
            IsEnabled = instances.Count > 0,
        };
        var instancePicker = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(24, 0, 0, 0),
            IsEnabled = false,
        };
        foreach (var inst in instances)
            instancePicker.Items.Add(inst.Name);
        if (preferredInstance is not null)
        {
            var idx = instances.ToList().FindIndex(i => string.Equals(i.Id, preferredInstance.Id, StringComparison.OrdinalIgnoreCase));
            instancePicker.SelectedIndex = idx >= 0 ? idx : (instances.Count > 0 ? 0 : -1);
        }
        else if (instances.Count > 0)
        {
            instancePicker.SelectedIndex = 0;
        }

        panel.Children.Add(includeLauncher);
        panel.Children.Add(onlyNonDefault);
        panel.Children.Add(includeDeveloper);
        panel.Children.Add(includeInstance);
        if (instances.Count > 0)
            panel.Children.Add(instancePicker);

        var dialog = Dialogs.Create(
            Loc.Get("ConfigTemplate_ExportTitle"),
            Dialogs.Scroll(panel, 520),
            primary: Loc.Get("ConfigTemplate_ExportConfirm"),
            close: Loc.Get("Common_CancelLabel"));

        void UpdateEnabled()
        {
            var launcherOn = includeLauncher.IsChecked == true;
            onlyNonDefault.IsEnabled = launcherOn;
            includeDeveloper.IsEnabled = launcherOn;
            var instanceOn = includeInstance.IsChecked == true && instances.Count > 0;
            instancePicker.IsEnabled = instanceOn;
            dialog.IsPrimaryButtonEnabled = launcherOn || (instanceOn && instancePicker.SelectedIndex >= 0);
        }

        includeLauncher.Checked += (_, _) => UpdateEnabled();
        includeLauncher.Unchecked += (_, _) => UpdateEnabled();
        includeInstance.Checked += (_, _) => UpdateEnabled();
        includeInstance.Unchecked += (_, _) => UpdateEnabled();
        instancePicker.SelectionChanged += (_, _) => UpdateEnabled();
        UpdateEnabled();

        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
            return null;

        var chosenInstance = includeInstance.IsChecked == true && instancePicker.SelectedIndex >= 0 && instancePicker.SelectedIndex < instances.Count
            ? instances[instancePicker.SelectedIndex]
            : null;

        return new ConfigTemplateExportChoice(
            Name: nameBox.Text.Trim(),
            Description: descBox.Text.Trim(),
            Author: authorBox.Text.Trim(),
            IncludeLauncher: includeLauncher.IsChecked == true,
            OnlyNonDefaultLauncher: onlyNonDefault.IsChecked == true,
            IncludeDeveloper: includeDeveloper.IsChecked == true,
            Instance: chosenInstance);
    }

    // ── Field diff rendering ─────────────────────────────────────────────

    private static void AddDiffGroup(StackPanel container, string headerText, IReadOnlyList<ConfigDiffEntry> entries, bool isInstance)
    {
        var group = new StackPanel { Spacing = 6, Margin = new Thickness(0, container.Children.Count > 0 ? 6 : 0, 0, 0) };
        group.Children.Add(new TextBlock
        {
            Text = headerText,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("TextFillColorSecondaryBrush"),
        });

        foreach (var entry in entries)
            group.Children.Add(BuildDiffRow(entry, isInstance));

        container.Children.Add(group);
    }

    private static Border BuildDiffRow(ConfigDiffEntry entry, bool isInstance)
    {
        var row = new StackPanel { Spacing = 6 };

        // Top line: friendly name + monospace key path + badges
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelStack = new StackPanel { Spacing = 1 };
        var friendly = FriendlyLabel(entry, isInstance);
        var labelText = new TextBlock
        {
            Text = friendly,
            FontWeight = FontWeights.SemiBold,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(labelText, friendly);
        labelStack.Children.Add(labelText);

        var keyText = new TextBlock
        {
            Text = entry.KeyPath,
            FontFamily = s_mono,
            FontSize = 11,
            Foreground = Brush("TextFillColorTertiaryBrush"),
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(keyText, entry.KeyPath);
        labelStack.Children.Add(keyText);
        top.Children.Add(labelStack);

        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (entry.IsSensitive)
            badges.Children.Add(Pill(Loc.Get("ConfigTemplate_BadgeSensitive"), "SystemFillColorCautionBackgroundBrush", "SystemFillColorCautionBrush"));
        if (entry.RequiresRestart)
            badges.Children.Add(Pill(Loc.Get("ConfigTemplate_BadgeRestart"), "SystemFillColorNeutralBackgroundBrush", "TextFillColorSecondaryBrush"));

        var (kindText, kindBg, kindFg) = entry.Kind switch
        {
            ConfigDiffChangeKind.Added => (Loc.Get("ConfigTemplate_KindAdded"), "SystemFillColorSuccessBackgroundBrush", "SystemFillColorSuccessBrush"),
            ConfigDiffChangeKind.Removed => (Loc.Get("ConfigTemplate_KindRemoved"), "SystemFillColorCriticalBackgroundBrush", "SystemFillColorCriticalBrush"),
            ConfigDiffChangeKind.Reset => (Loc.Get("ConfigTemplate_KindReset"), "SystemFillColorAttentionBackgroundBrush", "SystemFillColorAttentionBrush"),
            _ => (Loc.Get("ConfigTemplate_KindModified"), "SystemFillColorAttentionBackgroundBrush", "SystemFillColorAttentionBrush"),
        };
        badges.Children.Add(Pill(kindText, kindBg, kindFg));
        Grid.SetColumn(badges, 1);
        top.Children.Add(badges);
        row.Children.Add(top);

        // Bottom line: before → after
        var values = new Grid { ColumnSpacing = 8 };
        values.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        values.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        values.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        values.Children.Add(ValueBox(entry.BeforeValue, isNew: false));
        var arrow = new TextBlock
        {
            Text = "→",
            Foreground = Brush("TextFillColorTertiaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(arrow, 1);
        values.Children.Add(arrow);

        var afterBox = ValueBox(entry.AfterValue, isNew: true);
        Grid.SetColumn(afterBox, 2);
        values.Children.Add(afterBox);
        row.Children.Add(values);

        return new Border
        {
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = row,
        };
    }

    private static Border ValueBox(string? value, bool isNew)
    {
        var isUnset = value is null;
        var text = isUnset
            ? Loc.Get("ConfigTemplate_ValueUnset")
            : value!;

        var tb = new TextBlock
        {
            Text = isUnset ? text : (isNew ? "+ " : "− ") + text,
            FontFamily = isUnset ? (FontFamily)Application.Current.Resources["ContentControlThemeFontFamily"] : s_mono,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 4,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
            Foreground = isUnset
                ? Brush("TextFillColorTertiaryBrush")
                : Brush(isNew ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush"),
        };
        if (!isUnset)
            ToolTipService.SetToolTip(tb, value);
        if (isUnset)
            tb.FontStyle = Windows.UI.Text.FontStyle.Italic;

        return new Border
        {
            Background = Brush(isUnset
                ? "SubtleFillColorSecondaryBrush"
                : isNew ? "SystemFillColorSuccessBackgroundBrush" : "SystemFillColorCriticalBackgroundBrush"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 4, 8, 4),
            Child = tb,
        };
    }

    private static Border Pill(string text, string bgKey, string fgKey) => new()
    {
        Background = Brush(bgKey),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1, 6, 2),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(fgKey),
        },
    };

    private static void RenderUnifiedDiff(RichTextBlock target, string diff)
    {
        target.Blocks.Clear();
        if (string.IsNullOrEmpty(diff))
            return;

        var paragraph = new Paragraph();
        var lines = diff.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                paragraph.Inlines.Add(new LineBreak());

            var line = lines[i];
            var run = new Run { Text = line };
            if (line.StartsWith("+++ ", StringComparison.Ordinal) || line.StartsWith("--- ", StringComparison.Ordinal))
            {
                run.FontWeight = FontWeights.SemiBold;
                run.Foreground = Brush("TextFillColorSecondaryBrush");
            }
            else if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                run.Foreground = Brush("AccentTextFillColorPrimaryBrush");
            }
            else if (line.StartsWith('+'))
            {
                run.Foreground = Brush("SystemFillColorSuccessBrush");
            }
            else if (line.StartsWith('-'))
            {
                run.Foreground = Brush("SystemFillColorCriticalBrush");
            }
            else
            {
                run.Foreground = Brush("TextFillColorSecondaryBrush");
            }
            paragraph.Inlines.Add(run);
        }
        target.Blocks.Add(paragraph);
    }

    private static string FriendlyLabel(ConfigDiffEntry entry, bool isInstance)
    {
        var keyPath = entry.KeyPath;
        if (isInstance && keyPath.StartsWith("environment.", StringComparison.OrdinalIgnoreCase))
            return Loc.Format("ConfigTemplate_EnvVarLabel", keyPath["environment.".Length..]);

        if (entry.LabelKey is { Length: > 0 } resKey)
        {
            var loc = Loc.Get(resKey);
            if (!string.IsNullOrEmpty(loc) && loc != resKey)
                return loc;
        }

        // Fallback: humanize camelCase leaf segment cleanly (e.g. "developer.customFlag" -> "Custom flag").
        var leaf = keyPath.Contains('.', StringComparison.Ordinal) ? keyPath[(keyPath.LastIndexOf('.') + 1)..] : keyPath;
        if (string.IsNullOrEmpty(leaf))
            return keyPath;
        var chars = new List<char>(leaf.Length + 6) { char.ToUpperInvariant(leaf[0]) };
        for (var i = 1; i < leaf.Length; i++)
        {
            if (char.IsUpper(leaf[i]) && !char.IsUpper(leaf[i - 1]))
                chars.Add(' ');
            chars.Add(char.ToLowerInvariant(leaf[i]));
        }
        return new string(chars.ToArray());
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}
