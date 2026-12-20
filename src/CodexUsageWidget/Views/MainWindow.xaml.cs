using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CodexUsageWidget.Application;
using CodexUsageWidget.Domain;
using CodexUsageWidget.Infrastructure.Settings;
using CodexUsageWidget.Infrastructure.Windows;
using CodexUsageWidget.Localization;
using CodexUsageWidget.Views.ViewModels;

namespace CodexUsageWidget.Views;

public partial class MainWindow : Window
{
    private const double CompactBaseHeight = 236d;
    private const double CompactLimitRowHeight = 56d;
    private const double CompactMaximumHeight = 292d;
    private const double DetailedHeight = 620d;

    private readonly UsageMonitor _usageMonitor;
    private readonly UsageMonitor _claudeMonitor;
    private readonly AlwaysOnTopPreferenceStore _alwaysOnTopStore;
    private readonly ProviderVisibilityStore _providerVisibilityStore;
    private ProviderVisibility _providerVisibility;
    private UsageSnapshot? _claudeSnapshot;
    private string? _claudeErrorKey;
    private readonly RateLimitResetUseCase _resetUseCase;
    private readonly CodexActivityMonitor _activityMonitor;
    private readonly IActivityHookSetupService _activityHookSetupService;
    private readonly ICodexLauncher _codexLauncher;
    private readonly ICodexCliStatus? _codexCliStatus;
    private readonly TaskbarLabelPreferenceStore _taskbarLabelStore;
    private bool _taskbarLabelEnabled;
    private readonly DisplayModeStore _displayModeStore;
    private readonly WidgetDensityStore _densityStore;
    private readonly DisplayedLimitPreferenceStore _displayedLimitPreferenceStore;
    private readonly TimeFormatPreferenceStore _timeFormatPreferenceStore;
    private readonly StartupRegistrationService _startupRegistration;
    private readonly TrayIconService _trayIcon;
    private readonly AppThemeController _themeController;
    private readonly AppLanguageController _languageController;
    private readonly TaskbarLabelWindow _taskbarLabel = new();
    private readonly WidgetVisibilityController _widgetVisibility;
    private readonly MainWindowCloseState _closeState = new();
    private SettingsWindow? _settingsWindow;
    private WidgetDisplayMode _displayMode;
    private WidgetDensity _density;
    private DisplayedLimitPreference _displayedLimitPreference;
    private TimeFormatPreference _timeFormatPreference;
    private UsageSnapshot? _latestSnapshot;
    private UsageWidgetViewModel _viewModel = UsageWidgetViewModel.Loading();
    private bool _isRealActivityActive;
    private bool _isActivityPreviewEnabled;
    private bool _isSettingsOpen;
    private bool _isResetDialogOpen;
    private bool _resetUsePending;
    private bool _shutdownStarted;

    public MainWindow(
        UsageMonitor usageMonitor,
        RateLimitResetUseCase resetUseCase,
        CodexActivityMonitor activityMonitor,
        IActivityHookSetupService activityHookSetupService,
        ICodexLauncher codexLauncher,
        DisplayModeStore displayModeStore,
        WidgetDensityStore densityStore,
        DisplayedLimitPreferenceStore displayedLimitPreferenceStore,
        StartupRegistrationService startupRegistration,
        TrayIconService trayIcon,
        AppThemeController themeController,
        AppLanguageController languageController,
        TimeFormatPreferenceStore timeFormatPreferenceStore,
        UsageMonitor claudeMonitor,
        AlwaysOnTopPreferenceStore alwaysOnTopStore,
        ProviderVisibilityStore providerVisibilityStore,
        ICodexCliStatus? codexCliStatus = null,
        TaskbarLabelPreferenceStore? taskbarLabelStore = null)
    {
        _usageMonitor = usageMonitor;
        _claudeMonitor = claudeMonitor;
        _alwaysOnTopStore = alwaysOnTopStore;
        _providerVisibilityStore = providerVisibilityStore;
        _providerVisibility = providerVisibilityStore.Load();
        _resetUseCase = resetUseCase;
        _activityMonitor = activityMonitor;
        _activityHookSetupService = activityHookSetupService;
        _codexLauncher = codexLauncher;
        _codexCliStatus = codexCliStatus;
        _taskbarLabelStore = taskbarLabelStore ?? new TaskbarLabelPreferenceStore();
        _taskbarLabelEnabled = _taskbarLabelStore.Load();
        _displayModeStore = displayModeStore;
        _densityStore = densityStore;
        _displayedLimitPreferenceStore = displayedLimitPreferenceStore;
        _startupRegistration = startupRegistration;
        _trayIcon = trayIcon;
        _themeController = themeController;
        _languageController = languageController;
        _timeFormatPreferenceStore = timeFormatPreferenceStore;
        _displayMode = displayModeStore.Load();
        _density = densityStore.Load();
        _displayedLimitPreference = displayedLimitPreferenceStore.Load();
        _timeFormatPreference = timeFormatPreferenceStore.Load();
        _widgetVisibility = new WidgetVisibilityController(() => IsVisible, ShowWidget, Hide);

        InitializeComponent();
        Topmost = alwaysOnTopStore.Load();
        RenderClaude();
        _taskbarLabel.SetTimeFormatPreference(_timeFormatPreference);
        DataContext = _viewModel;
        ApplyDensity(repositionBottomEdge: false);
        WireEvents();
    }

    public bool StartsInTaskbarIndicatorMode => _displayMode == WidgetDisplayMode.TaskbarIndicator;

    private void WireEvents()
    {
        Loaded += MainWindowOnLoaded;
        Deactivated += MainWindowOnDeactivated;
        Closing += MainWindowOnClosing;

        _usageMonitor.RefreshStarted += UsageMonitorOnRefreshStarted;
        _usageMonitor.SnapshotUpdated += UsageMonitorOnSnapshotUpdated;
        _usageMonitor.RefreshFailed += UsageMonitorOnRefreshFailed;
        _claudeMonitor.SnapshotUpdated += snapshot => Dispatcher.BeginInvoke(() =>
        {
            _claudeSnapshot = snapshot;
            _claudeErrorKey = null;
            RenderClaude();
        });
        _claudeMonitor.RefreshFailed += key => Dispatcher.BeginInvoke(() =>
        {
            _claudeErrorKey = key;
            RenderClaude();
        });
        DetailedView.ResetUseRequested += DetailedViewOnResetUseRequested;
        _activityMonitor.ActivityChanged += ActivityMonitorOnActivityChanged;
        _taskbarLabel.OpenRequested += (_, _) =>
            Dispatcher.BeginInvoke(_widgetVisibility.Show, DispatcherPriority.ApplicationIdle);
        _taskbarLabel.ToggleRequested += (_, _) => _widgetVisibility.Toggle();
        _taskbarLabel.RefreshRequested += (_, _) =>
            Dispatcher.BeginInvoke(() => _ = RefreshAllAsync());
        _taskbarLabel.SettingsRequested += (_, _) => Dispatcher.BeginInvoke(ShowSettings);
        _taskbarLabel.ActivityPreviewChanged += (_, _) =>
            Dispatcher.BeginInvoke(() =>
            {
                _isActivityPreviewEnabled = _taskbarLabel.IsActivityPreviewEnabled;
                ApplyActivityIndicatorState();
            });
        _taskbarLabel.DesktopModeRequested += (_, _) =>
            Dispatcher.BeginInvoke(() => SetDisplayMode(WidgetDisplayMode.DesktopWidget));
        _taskbarLabel.UpdateCheckRequested += (_, _) =>
            Dispatcher.BeginInvoke(CheckForUpdates);
        _taskbarLabel.ExitRequested += (_, _) => Dispatcher.BeginInvoke(ExitApplication);

        _trayIcon.OpenRequested += (_, _) => Dispatcher.BeginInvoke(_widgetVisibility.Show);
        _trayIcon.RefreshRequested += (_, _) =>
            Dispatcher.BeginInvoke(() => _ = RefreshAllAsync());
        _trayIcon.SettingsRequested += (_, _) => Dispatcher.BeginInvoke(ShowSettings);
        _trayIcon.DesktopModeRequested += (_, _) =>
            Dispatcher.BeginInvoke(() => SetDisplayMode(WidgetDisplayMode.DesktopWidget));
        _trayIcon.TaskbarModeRequested += (_, _) =>
            Dispatcher.BeginInvoke(() => SetDisplayMode(WidgetDisplayMode.TaskbarIndicator));
        _trayIcon.UpdateCheckRequested += (_, _) =>
            Dispatcher.BeginInvoke(CheckForUpdates);
        _trayIcon.ExitRequested += (_, _) => Dispatcher.BeginInvoke(ExitApplication);
        _themeController.EffectiveThemeChanged += theme =>
            Dispatcher.BeginInvoke(() => _trayIcon.SetTheme(theme));
        _themeController.SystemThemeChanged += theme =>
            Dispatcher.BeginInvoke(() => _taskbarLabel.SetSystemTheme(theme));
    }

    private async void MainWindowOnLoaded(object sender, RoutedEventArgs e)
    {
        PositionNearWorkAreaEdge();
        _trayIcon.SetDisplayMode(_displayMode);
        _trayIcon.SetTheme(_themeController.EffectiveTheme);
        _taskbarLabel.SetSystemTheme(_themeController.SystemTheme);
        SetDisplayedLimitPreferenceState(_displayedLimitPreference);
        SetStartupRegistrationState(_startupRegistration.IsEnabled);
        UpdateTaskbarLabelVisibility();

        await Task.WhenAll(_usageMonitor.StartAsync(), _claudeMonitor.StartAsync());
    }

    private Task RefreshAllAsync() => Task.WhenAll(_usageMonitor.RefreshAsync(), _claudeMonitor.RefreshAsync());

    private void RenderClaude()
    {
        ClaudeView.DataContext = ClaudeUsageViewModel.Create(_claudeSnapshot, _claudeErrorKey, _timeFormatPreference);
        _trayIcon.UpdateClaudeUsage(_claudeSnapshot, _claudeErrorKey is not null);
    }

    private void UsageMonitorOnRefreshStarted() =>
        Dispatcher.BeginInvoke(() => SetViewModel(_viewModel.Syncing()));

    private void UsageMonitorOnSnapshotUpdated(UsageSnapshot snapshot) =>
        Dispatcher.BeginInvoke(() => RenderSnapshot(snapshot));

    private void UsageMonitorOnRefreshFailed(string message) =>
        Dispatcher.BeginInvoke(() => RenderError(message));

    private void ActivityMonitorOnActivityChanged(bool isActive) =>
        Dispatcher.BeginInvoke(() =>
        {
            _isRealActivityActive = isActive;
            ApplyActivityIndicatorState();
        });

    private void ApplyActivityIndicatorState()
    {
        var isActive = _isRealActivityActive || _isActivityPreviewEnabled;
        WidgetActivityDots.IsActive = isActive;
        _taskbarLabel.SetActivityState(isActive);
    }

    private void RenderSnapshot(UsageSnapshot snapshot)
    {
        _latestSnapshot = snapshot;
        var displayedWindow = ResolveDisplayedWindow(snapshot);
        var nextViewModel = UsageWidgetViewModel.FromSnapshot(
            snapshot,
            displayedWindow,
            _timeFormatPreference);
        SetViewModel(nextViewModel);
        if (_density == WidgetDensity.Detailed)
        {
            DetailedView.ScrollToTop();
        }
        else
        {
            ApplyDensity(repositionBottomEdge: true);
        }

        _trayIcon.UpdateUsage(displayedWindow?.RemainingPercent);
        _taskbarLabel.UpdateUsage(
            displayedWindow?.Label,
            displayedWindow?.RemainingPercent,
            displayedWindow?.ResetsAt);
    }

    private void RenderError(string message)
    {
        _latestSnapshot = null;
        SetViewModel(UsageWidgetViewModel.Error(message));
        _trayIcon.UpdateUsage(null);
        _taskbarLabel.UpdateUsage(null, null, null);
    }

    private void SetDisplayedLimitPreference(DisplayedLimitPreference preference)
    {
        _displayedLimitPreference = preference;
        _displayedLimitPreferenceStore.Save(preference);
        SetDisplayedLimitPreferenceState(preference);

        if (_latestSnapshot is { } snapshot)
        {
            RenderSnapshot(snapshot);
        }
    }

    private void SetDisplayedLimitPreferenceState(DisplayedLimitPreference preference)
    {
        _settingsWindow?.SetDisplayedLimitPreference(preference);
    }

    private UsageWindow? ResolveDisplayedWindow(UsageSnapshot snapshot)
    {
        var fiveHourAvailable = DisplayedUsageSelector.IsAvailable(
            snapshot,
            DisplayedLimitPreference.FiveHour);
        _settingsWindow?.SetFiveHourLimitAvailability(fiveHourAvailable);

        var resolvedPreference = DisplayedUsageSelector.ResolvePreference(
            snapshot,
            _displayedLimitPreference);
        if (resolvedPreference != _displayedLimitPreference)
        {
            _displayedLimitPreference = resolvedPreference;
            _displayedLimitPreferenceStore.Save(resolvedPreference);
            SetDisplayedLimitPreferenceState(resolvedPreference);
        }

        return DisplayedUsageSelector.Select(snapshot, _displayedLimitPreference);
    }

    private void SetViewModel(UsageWidgetViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private void ApplyDensity(bool repositionBottomEdge)
    {
        var previousBottom = IsLoaded ? Top + ActualHeight : 0d;
        var workArea = SystemParameters.WorkArea;
        var desiredHeight = _density == WidgetDensity.Detailed
            ? Math.Min(DetailedHeight, Math.Max(CompactMaximumHeight, workArea.Height - 40d - (_providerVisibility.Claude ? 205d : 0d)))
            : CalculateCompactHeight();
        if (!_providerVisibility.Codex) { desiredHeight = 110d; }
        desiredHeight += _providerVisibility.Claude ? 205d : !_providerVisibility.Codex ? 56d : 0d;

        MinHeight = desiredHeight;
        Height = desiredHeight;
        CompactView.Visibility = _providerVisibility.Codex && _density == WidgetDensity.Compact
            ? Visibility.Visible
            : Visibility.Collapsed;
        DetailedView.Visibility = _providerVisibility.Codex && _density == WidgetDensity.Detailed
            ? Visibility.Visible
            : Visibility.Collapsed;
        DensityGlyphRotation.Angle = _density == WidgetDensity.Detailed ? 180d : 0d;
        CodexHeader.Visibility = _providerVisibility.Codex ? Visibility.Visible : Visibility.Collapsed;
        CodexUpdatedText.Visibility = CodexHeader.Visibility;
        DensityButton.Visibility = CodexHeader.Visibility;
        ClaudeView.Visibility = _providerVisibility.Claude ? Visibility.Visible : Visibility.Collapsed;
        NoProvidersText.Visibility = !_providerVisibility.Codex && !_providerVisibility.Claude
            ? Visibility.Visible : Visibility.Collapsed;
        _trayIcon.SetProviderVisibility(_providerVisibility);
        DensityButton.ToolTip = _density == WidgetDensity.Detailed
            ? Strings.Get("Main_ShowCompact")
            : Strings.Get("Main_ShowDetails");

        if (_density == WidgetDensity.Detailed)
        {
            DetailedView.ScrollToTop();
        }

        if (repositionBottomEdge && IsLoaded)
        {
            Top = Math.Clamp(previousBottom - desiredHeight, workArea.Top, workArea.Bottom - desiredHeight);
        }
    }

    private double CalculateCompactHeight()
    {
        var additionalRows = Math.Max(0, _viewModel.GeneralLimits.Count - 1);
        return Math.Min(
            CompactMaximumHeight,
            CompactBaseHeight + additionalRows * CompactLimitRowHeight);
    }

    private void SetDensity(WidgetDensity density)
    {
        if (_density == density)
        {
            return;
        }

        _density = density;
        _densityStore.Save(_density);
        ApplyDensity(repositionBottomEdge: true);
    }

    private void PositionNearWorkAreaEdge()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 20 + WidgetSurface.Margin.Right;
        Top = workArea.Bottom - Height - 20 + WidgetSurface.Margin.Bottom;
    }

    private void ShowWidget()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        if (_density == WidgetDensity.Detailed)
        {
            DetailedView.ScrollToTop();
        }
    }

    private void ShowSettings()
    {
        if (_settingsWindow is { } existingWindow)
        {
            if (existingWindow.IsVisible)
            {
                existingWindow.Activate();
            }

            return;
        }

        var shouldReturnToTaskbar = _displayMode == WidgetDisplayMode.TaskbarIndicator;
        if (!IsVisible)
        {
            ShowWidget();
        }

        _isSettingsOpen = true;
        try
        {
            var fiveHourLimitAvailable = _latestSnapshot is { } snapshot &&
                DisplayedUsageSelector.IsAvailable(
                    snapshot,
                    DisplayedLimitPreference.FiveHour);
            var window = new SettingsWindow(
                _themeController.Preference,
                _density,
                _displayedLimitPreference,
                fiveHourLimitAvailable,
                _startupRegistration.IsEnabled,
                _activityHookSetupService,
                _codexLauncher,
                _themeController.AccentPalette,
                _languageController.Preference,
                _timeFormatPreference,
                codexCliStatus: _codexCliStatus)
            {
                Owner = this,
                ShowInTaskbar = ShowInTaskbar
            };
            _settingsWindow = window;
            window.SetAlwaysOnTop(Topmost);
            window.SetProviderVisibility(_providerVisibility);
            window.SetTaskbarLabelEnabled(_taskbarLabelEnabled);
            window.TaskbarLabelEnabledChanged += SetTaskbarLabelEnabled;
            window.ProviderVisibilityChanged += SetProviderVisibility;
            window.AlwaysOnTopChanged += SetAlwaysOnTop;
            window.ThemePreferenceChanged += _themeController.SetPreference;
            window.AccentPaletteChanged += _themeController.SetAccentPalette;
            window.WidgetDensityChanged += SetDensity;
            window.DisplayedLimitPreferenceChanged += SetDisplayedLimitPreference;
            window.StartWithWindowsChanged += SetStartupRegistration;
            window.LanguagePreferenceChanged += SetLanguagePreference;
            window.TimeFormatPreferenceChanged += SetTimeFormatPreference;
            window.ShowDialog();
        }
        finally
        {
            _settingsWindow = null;
            _isSettingsOpen = false;
            if (shouldReturnToTaskbar)
            {
                Hide();
            }
        }
    }

    private void SetDisplayMode(WidgetDisplayMode mode)
    {
        _displayMode = mode;
        _displayModeStore.Save(mode);
        _trayIcon.SetDisplayMode(mode);

        if (mode == WidgetDisplayMode.DesktopWidget)
        {
            _isActivityPreviewEnabled = false;
            _taskbarLabel.ResetActivityPreview();
            ApplyActivityIndicatorState();
            _taskbarLabel.HideLabel();
            ShowWidget();
            return;
        }

        UpdateTaskbarLabelVisibility();
        Hide();
    }

    private void SetStartupRegistration(bool enabled)
    {
        if (_startupRegistration.IsEnabled == enabled)
        {
            return;
        }

        if (_startupRegistration.TrySetEnabled(enabled))
        {
            SetStartupRegistrationState(enabled);
            return;
        }

        SetStartupRegistrationState(_startupRegistration.IsEnabled);
        System.Windows.MessageBox.Show(
            Strings.Get("Main_StartupPreferenceError"),
            Strings.Get("App_Name"),
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void SetStartupRegistrationState(bool enabled)
    {
        _settingsWindow?.SetStartWithWindowsEnabled(enabled);
    }

    private static void CheckForUpdates()
    {
        if (GitHubReleaseLauncher.TryOpenLatestRelease())
        {
            return;
        }

        System.Windows.MessageBox.Show(
            Strings.Get("Main_UpdateOpenError"),
            Strings.Get("App_Name"),
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void SetLanguagePreference(LanguagePreference preference)
    {
        _languageController.SetPreference(preference);
        RenderClaude();
        ApplyDensity(repositionBottomEdge: false);
        if (_latestSnapshot is { } snapshot)
        {
            RenderSnapshot(snapshot);
            return;
        }

        SetViewModel(UsageWidgetViewModel.Loading());
        _ = _usageMonitor.RefreshAsync();
    }

    private void SetTimeFormatPreference(TimeFormatPreference preference)
    {
        _timeFormatPreference = preference;
        _timeFormatPreferenceStore.Save(preference);
        _taskbarLabel.SetTimeFormatPreference(preference);
        RenderClaude();
        if (_latestSnapshot is { } snapshot)
        {
            RenderSnapshot(snapshot);
        }
    }

    private async void DetailedViewOnResetUseRequested(
        object? sender,
        Controls.RateLimitResetRequestedEventArgs e)
    {
        if (_resetUsePending)
        {
            return;
        }

        if (!ShowResetConfirmation(e.Credit))
        {
            return;
        }

        _resetUsePending = true;
        DetailedView.SetResetUsePending(pending: true);
        try
        {
            var result = await _resetUseCase.UseAsync(e.Credit.CreditId);
            if (result.Status is RateLimitResetUseStatus.NothingToReset)
            {
                ShowResetMessage(
                    Strings.Get("Usage_ResetNothingToReset"),
                    MessageBoxImage.Information);
            }
            else if (result.Status is RateLimitResetUseStatus.NoCredit)
            {
                ShowResetMessage(
                    Strings.Get("Usage_ResetNoCredit"),
                    MessageBoxImage.Warning);
            }
            else if (result.Status is RateLimitResetUseStatus.TimedOut)
            {
                ShowResetMessage(
                    Strings.Get("Error_ResponseTimeout"),
                    MessageBoxImage.Warning);
            }
            else if (result.Status is RateLimitResetUseStatus.Failed)
            {
                ShowResetMessage(
                    Strings.Format(
                        "Usage_ResetFailure",
                        result.ErrorMessage ?? string.Empty),
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            _resetUsePending = false;
            DetailedView.SetResetUsePending(pending: false);
        }
    }

    private bool ShowResetConfirmation(RateLimitResetCreditViewModel credit)
    {
        _isResetDialogOpen = true;
        try
        {
            var confirmation = new RateLimitResetConfirmationWindow(
                credit,
                _timeFormatPreference)
            {
                Owner = this
            };
            return confirmation.ShowDialog() == true;
        }
        finally
        {
            _isResetDialogOpen = false;
        }
    }

    private void ShowResetMessage(string message, MessageBoxImage image)
    {
        _isResetDialogOpen = true;
        try
        {
            System.Windows.MessageBox.Show(
                this,
                message,
                Strings.Get("Usage_RateLimitResets"),
                MessageBoxButton.OK,
                image);
        }
        finally
        {
            _isResetDialogOpen = false;
        }
    }

    private void Widget_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed ||
            e.OriginalSource is not DependencyObject source ||
            FindAncestor<System.Windows.Controls.Button>(source) is not null)
        {
            return;
        }

        DragMove();
    }

    private static T? FindAncestor<T>(DependencyObject source) where T : DependencyObject
    {
        for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }

    private async void RefreshButton_OnClick(object sender, RoutedEventArgs e) =>
        await RefreshAllAsync();

    private void DensityButton_OnClick(object sender, RoutedEventArgs e) =>
        SetDensity(
            _density == WidgetDensity.Compact
                ? WidgetDensity.Detailed
                : WidgetDensity.Compact);

    private void SettingsButton_OnClick(object sender, RoutedEventArgs e) => ShowSettings();

    private void HideButton_OnClick(object sender, RoutedEventArgs e) =>
        SetDisplayMode(WidgetDisplayMode.TaskbarIndicator);

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => ExitApplication();

    private void MainWindowOnDeactivated(object? sender, EventArgs e)
    {
        if (_displayMode == WidgetDisplayMode.TaskbarIndicator)
        {
            _widgetVisibility.HideOnDeactivated(
                _taskbarLabel.IsPointerOver,
                ownedDialogOpen: _isSettingsOpen || _isResetDialogOpen,
                alwaysOnTop: Topmost);
        }
    }

    private void ExitApplication()
    {
        _closeState.RequestExplicitExit();
        Close();
    }

    internal void NotifySessionEnding() => _closeState.NotifySessionEnding();

    private void MainWindowOnClosing(object? sender, CancelEventArgs e)
    {
        var closeAction = _closeState.GetCloseAction();
        if (closeAction == MainWindowCloseAction.MinimizeToTaskbar)
        {
            e.Cancel = true;
            SetDisplayMode(WidgetDisplayMode.TaskbarIndicator);
            return;
        }

        if (_shutdownStarted)
        {
            return;
        }

        _shutdownStarted = true;
        _taskbarLabel.HideLabel();
        _taskbarLabel.CloseLabel();
        _trayIcon.Dispose();
        _claudeMonitor.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _activityMonitor.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _usageMonitor.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (closeAction == MainWindowCloseAction.CloseAndShutdownApplication)
        {
            System.Windows.Application.Current.Shutdown();
        }
    }

    private void SetAlwaysOnTop(bool enabled)
    {
        if (_alwaysOnTopStore.TrySave(enabled))
        {
            Topmost = enabled;
            return;
        }

        _settingsWindow?.SetAlwaysOnTop(Topmost);
        System.Windows.MessageBox.Show(this, Strings.Get("Settings_SaveError"), Strings.Get("App_Name"),
            MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void UpdateTaskbarLabelVisibility()
    {
        if (_taskbarLabelEnabled && _providerVisibility.Codex &&
            _displayMode == WidgetDisplayMode.TaskbarIndicator)
            _taskbarLabel.ShowLabel();
        else
            _taskbarLabel.HideLabel();
    }

    private void SetTaskbarLabelEnabled(bool enabled)
    {
        if (_taskbarLabelStore.TrySave(enabled))
        {
            _taskbarLabelEnabled = enabled;
            UpdateTaskbarLabelVisibility();
            return;
        }

        _settingsWindow?.SetTaskbarLabelEnabled(_taskbarLabelEnabled);
        System.Windows.MessageBox.Show(this, Strings.Get("Settings_SaveError"), Strings.Get("App_Name"),
            MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void SetProviderVisibility(ProviderVisibility preference)
    {
        if (_providerVisibilityStore.TrySave(preference))
        {
            _providerVisibility = preference;
            ApplyDensity(repositionBottomEdge: true);
            UpdateTaskbarLabelVisibility();
            return;
        }

        _settingsWindow?.SetProviderVisibility(_providerVisibility);
        System.Windows.MessageBox.Show(this, Strings.Get("Settings_SaveError"), Strings.Get("App_Name"),
            MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
