using System.Windows;
using Scheduler.Core.Models;
using Scheduler.Core.Constants;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class SystemStatusWindow : FluentWindow
{
    private readonly UiSettingsStore _settingsStore;
    public bool FocusStartupOnLoad { get; set; }
    private bool _isPopulatingIdentity;

    public SystemStatusWindow(SystemStatusViewModel viewModel)
        : this(viewModel, null)
    {
    }

    internal SystemStatusWindow(SystemStatusViewModel viewModel, UiSettingsStore? settingsStore)
    {
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        Services.WindowPlacementHelper.ReleaseThemeOnClose(this);
        InitializeComponent();
        DataContext = viewModel;
        Closed += (_, _) => viewModel.IsClosed = true;
        _api = viewModel.ApiService;
        IdentityColor.ItemsSource = InstanceColors.Palette.Keys
            .Select(name => new { Name = name, Brush = InstanceVisuals.BrushFor(name) }).ToArray();
        IdentityName.TextChanged += (_, _) => RevalidateIdentity();
        IdentityColor.SelectionChanged += (_, _) => RevalidateIdentity();
        _api.InstanceChanged += PopulateIdentity;
        Closed += (_, _) => _api.InstanceChanged -= PopulateIdentity;
        PopulateIdentity();
        viewModel.ApiService.TrackWindow(this, Title);
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "SystemStatusWindow");
        Closed += (_, _) => UiSettingsStore.SaveWindowSize(this, _settingsStore, "SystemStatusWindow");
    }

    private readonly SchedulerApiService _api;
    private InstanceInfo? _original;

    private void PopulateIdentity()
    {
        if (_api.Instance is not { } info || info.InstanceId == Guid.Empty)
        {
            IdentitySection.Visibility = Visibility.Collapsed;
            return;
        }
        IdentitySection.Visibility = Visibility.Visible;
        if (_original != null && (IdentityName.Text != _original.DisplayName ||
            IdentityColor.SelectedValue as string != _original.AccentColor)) return;
        _original = info;
        _isPopulatingIdentity = true;
        try
        {
            IdentityName.Text = info.DisplayName;
            IdentityColor.SelectedValue = info.AccentColor;
        }
        finally
        {
            _isPopulatingIdentity = false;
        }
    }

    private async void ApplyIdentity_Click(object sender, RoutedEventArgs e) => await ApplyIdentityAsync();

    private bool _invalidIdentity;
    private InstanceUpdate CurrentIdentity() => new(IdentityName.Text, IdentityColor.SelectedValue as string ?? "");

    private void RevalidateIdentity()
    {
        if (!_isPopulatingIdentity)
        {
            IdentitySuccess.Visibility = Visibility.Collapsed;
        }
        if (_invalidIdentity) ValidateIdentity(CurrentIdentity());
    }

    private bool ValidateIdentity(InstanceUpdate update)
    {
        IdentityError.Text = string.Join(" ", update.Validate().Values.SelectMany(x => x));
        _invalidIdentity = IdentityError.Text.Length != 0;
        return !_invalidIdentity;
    }

    internal async Task ApplyIdentityAsync()
    {
        IdentitySuccess.Visibility = Visibility.Collapsed;
        var update = CurrentIdentity();
        if (!ValidateIdentity(update)) return;
        IdentitySection.IsEnabled = false;
        try
        {
            await _api.UpdateInstanceAsync(update);
            _original = null;
            PopulateIdentity();
            IdentityError.Text = string.Empty;
            _invalidIdentity = false;
            IdentitySuccess.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            IdentityError.Text = $"套用失敗：{ex.Message}";
            IdentitySuccess.Visibility = Visibility.Collapsed;
        }
        finally { IdentitySection.IsEnabled = true; }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SystemStatusViewModel vm)
        {
            await vm.RefreshAsync();
        }
        if (FocusStartupOnLoad)
        {
            ScrollToStartupSection();
        }
    }

    internal void ScrollToStartupSection()
    {
        StartupTaskGroupBox.BringIntoView();
        RegisterStartupButton.Focus();
    }
}
