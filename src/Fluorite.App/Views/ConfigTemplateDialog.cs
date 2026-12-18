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
    ConfigTemplateDocument Document,
    GameInstance? Instance);

/// <summary>
/// Confirmation diff dialog and export dialog for Fluorite config templates (<c>.flconfig</c>).
/// Applying a template always requires explicit user confirmation after reviewing the clean diff.
/// </summary>
public static class ConfigTemplateDialog
{
    private static readonly FontFamily s_mono = new("Cascadia Mono, Consolas");
    private const int MaxDisplayedWarnings = 10;
    private const int MaxRenderedDiffEntries = 200;
    private const int MaxRenderedDiffLines = 1200;

    private static (double Width, double Height, double LeftWidth) ComputeDialogDimensions()
    {
        var width = 860d;
        var height = 460d;
        if (Dialogs.Owner?.Content is FrameworkElement host)
        {
            if (host.ActualWidth > 0)
                width = Math.Clamp(host.ActualWidth - 120d, 560d, 860d);
            if (host.ActualHeight > 0)
                height = Math.Clamp(host.ActualHeight - 200d, 320d, 460d);
        }
        var leftWidth = Math.Clamp(Math.Round(width * 0.37), 220d, 320d);
        return (width, height, leftWidth);
    }

    public static async Task<ConfigTemplateConfirmResult?> ShowConfirmAsync(
        ConfigTemplateDocument template,
        IReadOnlyList<string> parseWarnings,
        string sourcePath,
        LauncherSettings currentLauncher,
        IReadOnlyList<GameInstance> availableInstances,
        GameInstance? preferredInstance)
    {
        var (dialogWidth, dialogHeight, leftColWidth) = ComputeDialogDimensions();
        var layout = new Grid
        {
            Width = dialogWidth,
            Height = dialogHeight,
            ColumnSpacing = 20,
        };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(leftColWidth) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // ── Left column: metadata, warnings & target instances ───────────
        var leftPanel = new StackPanel { Spacing = 10 };
        var leftScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 12, 0),
            Content = leftPanel,
        };
        layout.Children.Add(leftScroll);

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

        leftPanel.Children.Add(new Border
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
        leftPanel.Children.Add(sensitiveBar);
        leftPanel.Children.Add(warningsBar);
        leftPanel.Children.Add(restartBar);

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
                    Child = listPanel,
                });
            }

            leftPanel.Children.Add(targetSection);
        }

        // ── Right column: clean diff preview (Changes | JSON diff) ───────
        var diffPane = new Grid { RowSpacing = 8 };
        diffPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        diffPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var diffHeader = new Grid { ColumnSpacing = 8 };
        diffHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        diffHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var summaryText = new TextBlock
        {
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        diffHeader.Children.Add(summaryText);

        var modeSwitcher = new Segmented { SelectedIndex = 0 };
        modeSwitcher.Items.Add(new SegmentedItem { Content = Loc.Get("ConfigTemplate_ViewChanges") });
        modeSwitcher.Items.Add(new SegmentedItem { Content = Loc.Get("ConfigTemplate_ViewJsonDiff") });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(modeSwitcher, Loc.Get("ConfigTemplate_ViewModeA11y"));
        Grid.SetColumn(modeSwitcher, 1);
        diffHeader.Children.Add(modeSwitcher);
        diffPane.Children.Add(diffHeader);

        var diffHost = new Grid();
        Grid.SetRow(diffHost, 1);

        var fieldsPanel = new StackPanel { Spacing = 8 };
        var fieldsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 14, 4),
            Content = fieldsPanel,
        };

        var jsonDiffBlock = new RichTextBlock
        {
            FontFamily = s_mono,
            FontSize = 12,
            LineHeight = 18,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.NoWrap,
        };
        var jsonDiffScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12, 10, 16, 18),
            Content = jsonDiffBlock,
        };
        var jsonDiffBorder = new Border
        {
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Visibility = Visibility.Collapsed,
            Child = jsonDiffScroll,
        };

        var emptyStateText = new TextBlock
        {
            Foreground = Brush("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(16),
            Visibility = Visibility.Collapsed,
        };

        diffHost.Children.Add(emptyStateText);
        diffHost.Children.Add(fieldsScroll);
        diffHost.Children.Add(jsonDiffBorder);
        diffPane.Children.Add(diffHost);

        Grid.SetColumn(diffPane, 1);
        layout.Children.Add(diffPane);

        var dialog = Dialogs.Create(
            Loc.Get("ConfigTemplate_ConfirmTitle"),
            layout,
            primary: Loc.Get("ConfigTemplate_Apply"),
            close: Loc.Get("Common_CancelLabel"));
        // Safety-first: default focus on Cancel so accidental Enter never applies an external config.
        dialog.DefaultButton = ContentDialogButton.Close;
        dialog.Resources["ContentDialogMaxWidth"] = dialogWidth + 100d;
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
            if (showJson)
                jsonDiffScroll.ChangeView(0, 0, null, disableAnimation: true);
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
            {
                var shown = currentPlan.Warnings.Count <= MaxDisplayedWarnings
                    ? string.Join(", ", currentPlan.Warnings)
                    : string.Join(", ", currentPlan.Warnings.Take(MaxDisplayedWarnings))
                      + " " + Loc.Format("ConfigTemplate_MoreItems", currentPlan.Warnings.Count - MaxDisplayedWarnings);
                warningsBar.Message = Loc.Format("ConfigTemplate_UnknownKeysMessage", shown);
            }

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

            // Render field-by-field diff (capped to keep huge templates responsive).
            fieldsPanel.Children.Clear();
            var renderedEntries = 0;
            if (currentPlan.LauncherPlan is { HasChanges: true } lp)
            {
                var regular = lp.Changes.Where(c => c.Section != "developer").ToList();
                var dev = lp.Changes.Where(c => c.Section == "developer").ToList();
                if (regular.Count > 0 && renderedEntries < MaxRenderedDiffEntries)
                    renderedEntries += AddDiffGroup(fieldsPanel, Loc.Get("ConfigTemplate_SectionLauncher"), regular, isInstance: false, MaxRenderedDiffEntries - renderedEntries);
                if (dev.Count > 0 && renderedEntries < MaxRenderedDiffEntries)
                    renderedEntries += AddDiffGroup(fieldsPanel, Loc.Get("ConfigTemplate_SectionDeveloper"), dev, isInstance: false, MaxRenderedDiffEntries - renderedEntries);
            }
            foreach (var ip in currentPlan.InstancePlans)
            {
                if (ip.HasChanges && renderedEntries < MaxRenderedDiffEntries)
                    renderedEntries += AddDiffGroup(fieldsPanel, Loc.Format("ConfigTemplate_SectionInstance", ip.TargetName), ip.Changes, isInstance: true, MaxRenderedDiffEntries - renderedEntries);
            }
            if (total > renderedEntries)
            {
                fieldsPanel.Children.Add(new TextBlock
                {
                    Text = Loc.Format("ConfigTemplate_DiffEntriesTruncated", renderedEntries, total),
                    Foreground = Brush("TextFillColorSecondaryBrush"),
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    Margin = new Thickness(2, 4, 2, 4),
                    TextWrapping = TextWrapping.Wrap,
                });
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
        LauncherSettings currentLauncher,
        IReadOnlyList<GameInstance> instances,
        GameInstance? preferredInstance)
    {
        var (dialogWidth, dialogHeight, leftColWidth) = ComputeDialogDimensions();
        var layout = new Grid
        {
            Width = dialogWidth,
            Height = dialogHeight,
            ColumnSpacing = 20,
        };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(leftColWidth) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // ── Left column: metadata & export options ───────────────────────
        var optionsPanel = new StackPanel { Spacing = 10 };
        optionsPanel.Children.Add(Dialogs.Text(Loc.Get("ConfigTemplate_ExportHint"), secondary: true));

        var nameBox = new TextBox
        {
            Header = Loc.Get("ConfigTemplate_FieldName"),
            PlaceholderText = Loc.Get("ConfigTemplate_FieldNamePlaceholder"),
            Text = preferredInstance?.Name ?? "",
            MaxLength = 100,
        };
        var authorBox = new TextBox
        {
            Header = Loc.Get("ConfigTemplate_FieldAuthor"),
            PlaceholderText = Loc.Get("ConfigTemplate_FieldAuthorPlaceholder"),
            MaxLength = 80,
        };
        var descBox = new TextBox
        {
            Header = Loc.Get("ConfigTemplate_FieldDescription"),
            PlaceholderText = Loc.Get("ConfigTemplate_FieldDescriptionPlaceholder"),
            MaxLength = 240,
        };
        optionsPanel.Children.Add(nameBox);
        optionsPanel.Children.Add(authorBox);
        optionsPanel.Children.Add(descBox);

        var includeLauncher = new CheckBox
        {
            Content = Loc.Get("ConfigTemplate_ExportIncludeLauncher"),
            IsChecked = preferredInstance is null,
        };
        var includeDeveloper = new CheckBox
        {
            Content = Loc.Get("ConfigTemplate_ExportIncludeDeveloper"),
            IsChecked = false,
        };
        var onlyNonDefault = new CheckBox
        {
            Content = Loc.Get("ConfigTemplate_ExportOnlyChanged"),
            IsChecked = true,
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
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(instancePicker, Loc.Get("ConfigTemplate_ExportIncludeInstance"));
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

        optionsPanel.Children.Add(includeLauncher);
        optionsPanel.Children.Add(includeDeveloper);
        optionsPanel.Children.Add(onlyNonDefault);
        optionsPanel.Children.Add(includeInstance);
        if (instances.Count > 0)
            optionsPanel.Children.Add(instancePicker);

        var leftScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 12, 0),
            Content = optionsPanel,
        };
        layout.Children.Add(leftScroll);

        // ── Right column: live export preview ────────────────────────────
        var previewPane = new Grid { RowSpacing = 8 };
        previewPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var previewHeader = new Grid { ColumnSpacing = 8 };
        previewHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        previewHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        previewHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var previewSummary = new TextBlock
        {
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        previewHeader.Children.Add(previewSummary);

        var quickSelect = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var selectAllFieldsBtn = new HyperlinkButton { Content = Loc.Get("ConfigTemplate_SelectAll"), Padding = new Thickness(6, 2, 6, 2) };
        var clearFieldsBtn = new HyperlinkButton { Content = Loc.Get("ConfigTemplate_SelectNone"), Padding = new Thickness(6, 2, 6, 2) };
        quickSelect.Children.Add(selectAllFieldsBtn);
        quickSelect.Children.Add(clearFieldsBtn);
        Grid.SetColumn(quickSelect, 1);
        previewHeader.Children.Add(quickSelect);

        var previewMode = new Segmented { SelectedIndex = 0 };
        previewMode.Items.Add(new SegmentedItem { Content = Loc.Get("ConfigTemplate_ExportViewFields") });
        previewMode.Items.Add(new SegmentedItem { Content = Loc.Get("ConfigTemplate_ExportViewJson") });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(previewMode, Loc.Get("ConfigTemplate_ExportViewModeA11y"));
        Grid.SetColumn(previewMode, 2);
        previewHeader.Children.Add(previewMode);
        previewPane.Children.Add(previewHeader);

        var sensitiveBar = new InfoBar
        {
            Severity = InfoBarSeverity.Warning,
            IsClosable = false,
            Message = Loc.Get("ConfigTemplate_ExportSensitiveNote"),
            IsOpen = false,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetRow(sensitiveBar, 1);
        previewPane.Children.Add(sensitiveBar);

        var previewContentHost = new Grid();
        Grid.SetRow(previewContentHost, 2);

        var previewFields = new StackPanel { Spacing = 6 };
        var previewFieldsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 12, 0),
            Content = previewFields,
        };

        var previewJsonText = new TextBlock
        {
            FontFamily = s_mono,
            FontSize = 12,
            LineHeight = 18,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = Brush("TextFillColorSecondaryBrush"),
        };
        var previewJsonScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12, 10, 16, 18),
            Content = previewJsonText,
        };
        var previewJsonBorder = new Border
        {
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Visibility = Visibility.Collapsed,
            Child = previewJsonScroll,
        };

        var emptyHint = new TextBlock
        {
            Text = Loc.Get("ConfigTemplate_ExportEmptyHint"),
            Foreground = Brush("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(16),
            Visibility = Visibility.Collapsed,
        };

        previewContentHost.Children.Add(emptyHint);
        previewContentHost.Children.Add(previewFieldsScroll);
        previewContentHost.Children.Add(previewJsonBorder);
        previewPane.Children.Add(previewContentHost);

        Grid.SetColumn(previewPane, 1);
        layout.Children.Add(previewPane);

        var dialog = Dialogs.Create(
            Loc.Get("ConfigTemplate_ExportTitle"),
            layout,
            primary: Loc.Get("ConfigTemplate_ExportConfirm"),
            close: Loc.Get("Common_CancelLabel"));
        dialog.Resources["ContentDialogMaxWidth"] = dialogWidth + 100d;

        ConfigTemplateDocument? fullDoc = null;
        ConfigTemplateDocument? filteredDoc = null;
        IReadOnlyList<ConfigExportEntry> currentEntries = [];
        GameInstance? currentInstance = null;
        var excludedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fieldControls = new List<(string Key, CheckBox Box, UIElement Content)>();
        var suppressFieldToggle = false;

        void UpdatePreviewVisibility(bool resetJsonScroll = false)
        {
            var total = currentEntries.Count;
            var showJson = previewMode.SelectedIndex == 1;
            quickSelect.Visibility = !showJson && total > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (showJson)
            {
                emptyHint.Visibility = Visibility.Collapsed;
                previewFieldsScroll.Visibility = Visibility.Collapsed;
                previewJsonBorder.Visibility = Visibility.Visible;
                if (resetJsonScroll)
                    previewJsonScroll.ChangeView(0, 0, null, disableAnimation: true);
                return;
            }
            previewJsonBorder.Visibility = Visibility.Collapsed;
            emptyHint.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
            previewFieldsScroll.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void UpdateFilteredPreview()
        {
            if (fullDoc is null)
            {
                filteredDoc = null;
                sensitiveBar.IsOpen = false;
                sensitiveBar.Visibility = Visibility.Collapsed;
                previewSummary.Text = Loc.Get("ConfigTemplate_ExportCountZero");
                emptyHint.Text = Loc.Get("ConfigTemplate_ExportNoSectionHint");
                previewJsonText.Text = "";
                dialog.IsPrimaryButtonEnabled = false;
                UpdatePreviewVisibility();
                return;
            }

            emptyHint.Text = Loc.Get("ConfigTemplate_ExportEmptyHint");

            // Keep metadata fields (name/description/author) up to date without rebuilding field rows.
            fullDoc.Name = string.IsNullOrWhiteSpace(nameBox.Text) ? null : nameBox.Text.Trim();
            fullDoc.Description = string.IsNullOrWhiteSpace(descBox.Text) ? null : descBox.Text.Trim();
            fullDoc.Author = string.IsNullOrWhiteSpace(authorBox.Text) ? null : authorBox.Text.Trim();

            filteredDoc = ConfigTemplateEngine.FilterTemplate(fullDoc, excludedKeys);
            var selectedEntries = currentEntries.Where(e => !excludedKeys.Contains(e.SelectionKey)).ToList();
            var selectedCount = selectedEntries.Count;
            var totalCount = currentEntries.Count;

            var hasSecrets = selectedEntries.Any(e => e.MayContainSecrets);
            sensitiveBar.IsOpen = hasSecrets;
            sensitiveBar.Visibility = hasSecrets ? Visibility.Visible : Visibility.Collapsed;

            previewSummary.Text = totalCount == 0
                ? Loc.Get("ConfigTemplate_ExportCountZero")
                : selectedCount == totalCount
                    ? (selectedCount == 1 ? Loc.Get("ConfigTemplate_ExportCountOne") : Loc.Format("ConfigTemplate_ExportCountMany", selectedCount))
                    : Loc.Format("ConfigTemplate_ExportCountSelected", selectedCount, totalCount);

            dialog.IsPrimaryButtonEnabled = selectedCount > 0;
            previewJsonText.Text = ConfigTemplateEngine.Serialize(filteredDoc);
            UpdatePreviewVisibility();
        }

        void RebuildFieldList()
        {
            var launcherOn = includeLauncher.IsChecked == true;
            var devOn = includeDeveloper.IsChecked == true;
            onlyNonDefault.IsEnabled = launcherOn || devOn;
            var instanceOn = includeInstance.IsChecked == true && instances.Count > 0;
            instancePicker.IsEnabled = instanceOn;

            currentInstance = instanceOn && instancePicker.SelectedIndex >= 0 && instancePicker.SelectedIndex < instances.Count
                ? instances[instancePicker.SelectedIndex]
                : null;

            previewFields.Children.Clear();
            fieldControls.Clear();

            if (!launcherOn && !devOn && currentInstance is null)
            {
                fullDoc = null;
                currentEntries = [];
                UpdateFilteredPreview();
                return;
            }

            fullDoc = ConfigTemplateEngine.CreateTemplate(
                launcher: launcherOn || devOn ? currentLauncher : null,
                instance: currentInstance?.Manifest.Settings,
                onlyNonDefaultLauncher: onlyNonDefault.IsChecked == true,
                includeDeveloper: devOn,
                name: nameBox.Text.Trim(),
                description: descBox.Text.Trim(),
                author: authorBox.Text.Trim(),
                includeLauncherSettings: launcherOn);

            currentEntries = ConfigTemplateEngine.InspectEntries(fullDoc);

            var regularLauncher = currentEntries.Where(e => e.Section == "launcher").ToList();
            var devEntries = currentEntries.Where(e => e.Section == "developer").ToList();
            var instEntries = currentEntries.Where(e => e.Section == "instance").ToList();

            void OnToggle(string key, bool isChecked, UIElement content)
            {
                if (isChecked)
                    excludedKeys.Remove(key);
                else
                    excludedKeys.Add(key);
                content.Opacity = isChecked ? 1.0 : 0.55;
                if (!suppressFieldToggle)
                    UpdateFilteredPreview();
            }

            if (regularLauncher.Count > 0)
                AddExportGroup(previewFields, Loc.Get("ConfigTemplate_SectionLauncher"), regularLauncher, isInstance: false, excludedKeys, fieldControls, OnToggle);
            if (devEntries.Count > 0)
                AddExportGroup(previewFields, Loc.Get("ConfigTemplate_SectionDeveloper"), devEntries, isInstance: false, excludedKeys, fieldControls, OnToggle);
            if (instEntries.Count > 0 && currentInstance is not null)
                AddExportGroup(previewFields, Loc.Format("ConfigTemplate_SectionInstance", currentInstance.Name), instEntries, isInstance: true, excludedKeys, fieldControls, OnToggle);

            UpdateFilteredPreview();
        }

        selectAllFieldsBtn.Click += (_, _) =>
        {
            suppressFieldToggle = true;
            foreach (var (key, box, content) in fieldControls)
            {
                excludedKeys.Remove(key);
                box.IsChecked = true;
                content.Opacity = 1.0;
            }
            suppressFieldToggle = false;
            UpdateFilteredPreview();
        };
        clearFieldsBtn.Click += (_, _) =>
        {
            suppressFieldToggle = true;
            foreach (var (key, box, content) in fieldControls)
            {
                excludedKeys.Add(key);
                box.IsChecked = false;
                content.Opacity = 0.55;
            }
            suppressFieldToggle = false;
            UpdateFilteredPreview();
        };

        includeLauncher.Checked += (_, _) => RebuildFieldList();
        includeLauncher.Unchecked += (_, _) => RebuildFieldList();
        onlyNonDefault.Checked += (_, _) => RebuildFieldList();
        onlyNonDefault.Unchecked += (_, _) => RebuildFieldList();
        includeDeveloper.Checked += (_, _) => RebuildFieldList();
        includeDeveloper.Unchecked += (_, _) => RebuildFieldList();
        includeInstance.Checked += (_, _) => RebuildFieldList();
        includeInstance.Unchecked += (_, _) => RebuildFieldList();
        instancePicker.SelectionChanged += (_, _) => RebuildFieldList();
        nameBox.TextChanged += (_, _) => UpdateFilteredPreview();
        descBox.TextChanged += (_, _) => UpdateFilteredPreview();
        authorBox.TextChanged += (_, _) => UpdateFilteredPreview();
        previewMode.SelectionChanged += (_, _) => UpdatePreviewVisibility(resetJsonScroll: true);

        RebuildFieldList();

        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary || filteredDoc is null)
            return null;

        return new ConfigTemplateExportChoice(filteredDoc, currentInstance);
    }

    private static void AddExportGroup(
        StackPanel container,
        string headerText,
        IReadOnlyList<ConfigExportEntry> entries,
        bool isInstance,
        HashSet<string> excludedKeys,
        List<(string Key, CheckBox Box, UIElement Content)> controls,
        Action<string, bool, UIElement> onToggle)
    {
        var group = new StackPanel { Spacing = 4, Margin = new Thickness(0, container.Children.Count > 0 ? 6 : 0, 0, 0) };
        group.Children.Add(new TextBlock
        {
            Text = headerText,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("TextFillColorSecondaryBrush"),
        });

        foreach (var entry in entries)
        {
            var isSelected = !excludedKeys.Contains(entry.SelectionKey);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var cb = new CheckBox
            {
                IsChecked = isSelected,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = FriendlyLabel(entry.KeyPath, entry.LabelKey, isInstance);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cb, label);
            row.Children.Add(cb);

            // Keep the CheckBox at full opacity so it never looks disabled; only dim the text/value content.
            var contentGrid = new Grid
            {
                ColumnSpacing = 8,
                Opacity = isSelected ? 1.0 : 0.55,
            };
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            var labelBlock = new TextBlock
            {
                Text = label,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTipService.SetToolTip(labelBlock, label);
            left.Children.Add(labelBlock);

            var keyBlock = new TextBlock
            {
                Text = entry.KeyPath,
                FontFamily = s_mono,
                FontSize = 11,
                Foreground = Brush("TextFillColorTertiaryBrush"),
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTipService.SetToolTip(keyBlock, entry.KeyPath);
            left.Children.Add(keyBlock);
            contentGrid.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            if (entry.MayContainSecrets)
            {
                var privateBadge = Pill(Loc.Get("ConfigTemplate_BadgePrivate"), "SystemFillColorCautionBackgroundBrush", "SystemFillColorCautionBrush");
                ToolTipService.SetToolTip(privateBadge, Loc.Get("ConfigTemplate_BadgePrivateTip"));
                right.Children.Add(privateBadge);
            }
            var valueText = entry.Value ?? Loc.Get("ConfigTemplate_ValueUnset");
            var valBlock = new TextBlock
            {
                Text = valueText,
                FontFamily = entry.Value is null ? (FontFamily)Application.Current.Resources["ContentControlThemeFontFamily"] : s_mono,
                FontSize = 12,
                Foreground = Brush("TextFillColorSecondaryBrush"),
                MaxWidth = 180,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(valBlock, valueText);
            right.Children.Add(valBlock);
            Grid.SetColumn(right, 1);
            contentGrid.Children.Add(right);

            Grid.SetColumn(contentGrid, 1);
            row.Children.Add(contentGrid);

            var card = new Border
            {
                Background = Brush("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = Brush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Child = row,
            };

            var key = entry.SelectionKey;
            cb.Checked += (_, _) => onToggle(key, true, contentGrid);
            cb.Unchecked += (_, _) => onToggle(key, false, contentGrid);
            card.Tapped += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject src && IsInsideCheckBox(src, cb))
                    return;
                cb.IsChecked = cb.IsChecked != true;
            };

            controls.Add((key, cb, contentGrid));
            group.Children.Add(card);
        }

        container.Children.Add(group);
    }

    private static bool IsInsideCheckBox(DependencyObject current, CheckBox target)
    {
        for (var node = current; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, target))
                return true;
        }
        return false;
    }

    // ── Field diff rendering ─────────────────────────────────────────────

    private static int AddDiffGroup(StackPanel container, string headerText, IReadOnlyList<ConfigDiffEntry> entries, bool isInstance, int maxEntries)
    {
        var count = Math.Min(entries.Count, maxEntries);
        if (count <= 0)
            return 0;

        var group = new StackPanel { Spacing = 6, Margin = new Thickness(0, container.Children.Count > 0 ? 6 : 0, 0, 0) };
        group.Children.Add(new TextBlock
        {
            Text = headerText,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("TextFillColorSecondaryBrush"),
        });

        for (var i = 0; i < count; i++)
            group.Children.Add(BuildDiffRow(entries[i], isInstance));

        container.Children.Add(group);
        return count;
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

        // Never truncate sensitive values: a malicious template must not hide payloads past a 4-line cutoff.
        var allowTruncate = !entry.IsSensitive;
        values.Children.Add(ValueBox(entry.BeforeValue, isNew: false, allowTruncate));
        var arrow = new TextBlock
        {
            Text = "→",
            Foreground = Brush("TextFillColorTertiaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(arrow, 1);
        values.Children.Add(arrow);

        var afterBox = ValueBox(entry.AfterValue, isNew: true, allowTruncate);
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

    private static Border ValueBox(string? value, bool isNew, bool allowTruncate)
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
            IsTextSelectionEnabled = true,
            Foreground = isUnset
                ? Brush("TextFillColorTertiaryBrush")
                : Brush(isNew ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush"),
        };
        if (allowTruncate)
        {
            tb.MaxLines = 4;
            tb.TextTrimming = TextTrimming.CharacterEllipsis;
        }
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
        var limit = Math.Min(lines.Length, MaxRenderedDiffLines);
        for (var i = 0; i < limit; i++)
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
        if (lines.Length > limit)
        {
            paragraph.Inlines.Add(new LineBreak());
            paragraph.Inlines.Add(new Run
            {
                Text = Loc.Format("ConfigTemplate_DiffLinesTruncated", limit, lines.Length),
                Foreground = Brush("TextFillColorTertiaryBrush"),
            });
        }
        target.Blocks.Add(paragraph);
    }

    private static string FriendlyLabel(ConfigDiffEntry entry, bool isInstance) =>
        FriendlyLabel(entry.KeyPath, entry.LabelKey, isInstance);

    private static string FriendlyLabel(string keyPath, string? labelKey, bool isInstance)
    {
        if (isInstance && keyPath.StartsWith("environment.", StringComparison.OrdinalIgnoreCase))
            return Loc.Format("ConfigTemplate_EnvVarLabel", keyPath["environment.".Length..]);

        if (labelKey is { Length: > 0 } resKey)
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
