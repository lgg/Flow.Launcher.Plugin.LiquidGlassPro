using System;
using System.Windows;
using System.Windows.Controls;
using Flow.Launcher.Plugin.LiquidGlassPro.Core;

namespace Flow.Launcher.Plugin.LiquidGlassPro.UI;

public partial class SettingsControl : UserControl
{
    private readonly PluginSettings _settings;
    private readonly Action<bool> _onSettingsUpdated;
    private bool _loading = true;

    internal SettingsControl(PluginSettings settings, Action<bool> onSettingsUpdated)
    {
        _settings = settings;
        _onSettingsUpdated = onSettingsUpdated;
        _loading = true;
        InitializeComponent();
        LoadValues();
        Loaded += (_, _) => LoadValues();
    }

    private void LoadValues()
    {
        _loading = true;
        try
        {
            EnabledCheck.IsChecked = _settings.Enabled;
            AutoSyncThemeCheck.IsChecked = _settings.AutoSyncTheme;
            AdaptiveContrastCheck.IsChecked = _settings.AdaptiveContrast;
            SmoothOpenCheck.IsChecked = _settings.SmoothOpenAnimation;
            SnapshotAutoRefreshCheck.IsChecked = _settings.LiveWindowBackgroundRefresh;
            SourceCombo.SelectedIndex = (int)_settings.BackgroundSource;
            DdaCheck.IsChecked = _settings.ExperimentalDdaExclusion;
            DdaScopeCheck.IsChecked = _settings.DdaAdapterWideTrial;
            DdaWaitCheck.IsChecked = _settings.DdaWait;
            DdaCropCheck.IsChecked = _settings.DdaCompact;
            DdaAutoCropCheck.IsChecked = _settings.DdaAutoCrop;
            WgcEventsCheck.IsChecked = _settings.ExperimentalWgcEvents;
            WgcModernCheck.IsChecked = _settings.ExperimentalWgcModern;
            DuplicateOutput1Check.IsChecked = _settings.ExperimentalDuplicateOutput1;
            DdaRoiCheck.IsChecked = _settings.ExperimentalDirectRoi;
            DdaSinglePollCheck.IsChecked = _settings.DdaSinglePoll;
            DdaDirectCheck.IsChecked = _settings.DdaDirect;
            AsyncGpuCheck.IsChecked = _settings.ExperimentalAsyncOptical;
            OptimizedOpticsCheck.IsChecked = _settings.ExperimentalOptimizedOptics;
            CompClockCheck.IsChecked = _settings.ExperimentalCompositionPacing;
            UiProfCheck.IsChecked = _settings.TraceDispatcherOperations;
            StyleModeCombo.SelectedIndex = _settings.StyleMode == GlassStyleMode.LightFrost ? 1 : 0;
            MirrorSweepCombo.SelectedIndex = (int)_settings.MirrorSweep;

            SweepSpeedSlider.Value = _settings.SweepSpeed;
            SweepIntensitySlider.Value = _settings.SweepIntensity;
            SurfaceGlossSlider.Value = _settings.SurfaceGloss;

            CornerRadiusSlider.Value = _settings.CornerRadius;
            BlurSlider.Value = _settings.BlurRadius;
            BezelWidthSlider.Value = _settings.BezelWidth;
            RefractionSlider.Value = _settings.RefractionStrength;
            DispersionSlider.Value = _settings.EdgeDispersion;
            TintOpacitySlider.Value = _settings.TintOpacity;
            RimSlider.Value = _settings.RimHighlight;
            VibrancySlider.Value = _settings.Vibrancy;
            FpsSlider.Value = _settings.RefreshFps;

            UpdateValueLabels();
        }
        finally
        {
            _loading = false;
        }
    }

    private void UpdateValueLabels()
    {
        SweepSpeedVal.Text = $"{_settings.SweepSpeed:0.00}x";
        SweepIntensityVal.Text = $"{_settings.SweepIntensity:0.00}";
        SurfaceGlossVal.Text = $"{_settings.SurfaceGloss:0.00}";
        CornerRadiusVal.Text = $"{_settings.CornerRadius:0}";
        BlurVal.Text = $"{_settings.BlurRadius:0.0}";
        BezelWidthVal.Text = $"{_settings.BezelWidth:0}";
        RefractionVal.Text = $"{_settings.RefractionStrength:0.0}";
        DispersionVal.Text = $"{_settings.EdgeDispersion:0.00}";
        TintOpacityVal.Text = $"{_settings.TintOpacity:0.00}";
        RimVal.Text = $"{_settings.RimHighlight:0.00}";
        VibrancyVal.Text = $"{_settings.Vibrancy:0.00}";
        FpsVal.Text = _settings.RefreshFps == 0 ? "Open" : (_settings.RefreshFps.ToString());
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Enabled = EnabledCheck.IsChecked == true;
        _settings.AutoSyncTheme = AutoSyncThemeCheck.IsChecked == true;
        _settings.AdaptiveContrast = AdaptiveContrastCheck.IsChecked == true;
        _settings.SmoothOpenAnimation = SmoothOpenCheck.IsChecked == true;
        _settings.LiveWindowBackgroundRefresh = SnapshotAutoRefreshCheck.IsChecked == true;
        _onSettingsUpdated(false);
    }

    private void OnCaptureModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SourceCombo.SelectedIndex < 0) return;
        _settings.BackgroundSource = (BackgroundSourceMode)SourceCombo.SelectedIndex;
        _onSettingsUpdated(false);
    }

    private void OnPerformanceChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (ReferenceEquals(sender, DdaCheck)) _settings.ExperimentalDdaExclusion = DdaCheck.IsChecked == true;
        else if (ReferenceEquals(sender, DdaScopeCheck)) _settings.DdaAdapterWideTrial = DdaScopeCheck.IsChecked == true;
        else if (ReferenceEquals(sender, DdaWaitCheck)) _settings.DdaWait = DdaWaitCheck.IsChecked == true;
        else if (ReferenceEquals(sender, DdaCropCheck)) _settings.DdaCompact = DdaCropCheck.IsChecked == true;
        else if (ReferenceEquals(sender, DdaAutoCropCheck)) _settings.DdaAutoCrop = DdaAutoCropCheck.IsChecked == true;
        else if (ReferenceEquals(sender, WgcEventsCheck)) _settings.ExperimentalWgcEvents = WgcEventsCheck.IsChecked == true;
        else if (ReferenceEquals(sender, WgcModernCheck)) _settings.ExperimentalWgcModern = WgcModernCheck.IsChecked == true;
        else if (ReferenceEquals(sender, DuplicateOutput1Check)) _settings.ExperimentalDuplicateOutput1 = DuplicateOutput1Check.IsChecked == true;
        else if (ReferenceEquals(sender, DdaRoiCheck)) _settings.ExperimentalDirectRoi = DdaRoiCheck.IsChecked == true;
        else if (ReferenceEquals(sender, DdaSinglePollCheck)) _settings.DdaSinglePoll = DdaSinglePollCheck.IsChecked == true;
        else if (ReferenceEquals(sender, DdaDirectCheck)) _settings.DdaDirect = DdaDirectCheck.IsChecked == true;
        else if (ReferenceEquals(sender, AsyncGpuCheck)) _settings.ExperimentalAsyncOptical = AsyncGpuCheck.IsChecked == true;
        else if (ReferenceEquals(sender, OptimizedOpticsCheck)) _settings.ExperimentalOptimizedOptics = OptimizedOpticsCheck.IsChecked == true;
        else if (ReferenceEquals(sender, CompClockCheck)) _settings.ExperimentalCompositionPacing = CompClockCheck.IsChecked == true;
        else if (ReferenceEquals(sender, UiProfCheck)) _settings.TraceDispatcherOperations = UiProfCheck.IsChecked == true;
        _onSettingsUpdated(false);
    }

    private void OnStyleModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.StyleMode = StyleModeCombo.SelectedIndex == 1 ? GlassStyleMode.LightFrost : GlassStyleMode.DarkGlass;
        _settings.Preset = GlassPreset.Custom;
        _onSettingsUpdated(true);
    }

    private void OnMirrorSweepChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.MirrorSweep = MirrorSweepCombo.SelectedIndex switch
        {
            0 => MirrorSweepMode.Off,
            1 => MirrorSweepMode.OnOpen,
            _ => MirrorSweepMode.Continuous
        };
        _onSettingsUpdated(false);
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        bool cornerChanged = Math.Abs(_settings.CornerRadius - CornerRadiusSlider.Value) > 0.4;

        _settings.SweepSpeed = SweepSpeedSlider.Value;
        _settings.SweepIntensity = SweepIntensitySlider.Value;
        _settings.SurfaceGloss = SurfaceGlossSlider.Value;
        _settings.CornerRadius = CornerRadiusSlider.Value;
        _settings.BlurRadius = BlurSlider.Value;
        _settings.BezelWidth = BezelWidthSlider.Value;
        _settings.RefractionStrength = RefractionSlider.Value;
        _settings.EdgeDispersion = DispersionSlider.Value;
        _settings.TintOpacity = TintOpacitySlider.Value;
        _settings.RimHighlight = RimSlider.Value;
        _settings.Vibrancy = VibrancySlider.Value;
        _settings.RefreshFps = (int)Math.Round(FpsSlider.Value);
        _settings.Preset = GlassPreset.Custom;

        UpdateValueLabels();
        _onSettingsUpdated(cornerChanged);
    }

    private void ApplyPreset(GlassPreset preset)
    {
        _settings.ApplyPreset(preset);
        LoadValues();
        _onSettingsUpdated(true);
    }

    private void OnPresetCrystalDark(object sender, RoutedEventArgs e) => ApplyPreset(GlassPreset.CrystalDark);
    private void OnPresetFrostedObsidian(object sender, RoutedEventArgs e) => ApplyPreset(GlassPreset.FrostedObsidian);
    private void OnPresetArcticFrost(object sender, RoutedEventArgs e) => ApplyPreset(GlassPreset.ArcticFrost);
    private void OnPresetEco(object sender, RoutedEventArgs e) => ApplyPreset(GlassPreset.Eco);
    private void OnPresetPrismEdge(object sender, RoutedEventArgs e) => ApplyPreset(GlassPreset.PrismEdge);

    private void OnSyncThemeClick(object sender, RoutedEventArgs e)
    {
        _onSettingsUpdated(true);
    }
}
