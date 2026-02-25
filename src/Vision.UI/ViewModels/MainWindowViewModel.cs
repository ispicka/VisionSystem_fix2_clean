using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vision.Core;
using Vision.Service.Services; // VisionVerifyEngine
using Vision.UI.Settings;
using Vision.UI.Services;
using Vision.UI.Views;

namespace Vision.UI.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly DispatcherTimer _timer;
    private readonly CancellationTokenSource _cts = new();

    private bool _suppressModeApply = false;
    private bool _suppressSideSwitch = false;

    private readonly string _userSettingsPath;
    private UserAppSettings _userSettings;

    private SideId _activeSide = SideId.Left;

    // Dashboard VM
    public DashboardViewModel Dashboard { get; } = new();

    // Settings VM (PLC/handshake)
    public SettingsViewModel Settings { get; }

    [ObservableProperty] private object currentView;

    public ObservableCollection<string> LogLines { get; } = new();

    [ObservableProperty] private string plcText = "PLC: n/a";

    [ObservableProperty] private int modeIndex = 0;

    partial void OnModeIndexChanged(int value)
    {
        if (_suppressModeApply) return;
        ApplyModeFromIndex(value);
    }

    // =======================
    // Cameras (file-picked images)
    // =======================
    [ObservableProperty] private Bitmap? leftBitmap;
    [ObservableProperty] private Bitmap? rightBitmap;

    [ObservableProperty] private string leftImagePath = "n/a";
    [ObservableProperty] private string rightImagePath = "n/a";

    private byte[]? _leftRaw;
    private byte[]? _rightRaw;

    // =======================
    // Vision verify panel state
    // =======================
    [ObservableProperty] private bool visionIsLeft = true;
    [ObservableProperty] private bool visionIsRight = false;

    [ObservableProperty] private string visionStatusText = "Vybráno: Left";

    partial void OnVisionIsLeftChanged(bool value)
    {
        if (_suppressSideSwitch) return;
        if (value) SwitchVisionSide(SideId.Left);
    }

    partial void OnVisionIsRightChanged(bool value)
    {
        if (_suppressSideSwitch) return;
        if (value) SwitchVisionSide(SideId.Right);
    }

    // Thresholds (bound in VisionView)
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ThrRLabel))] private int thrR = 40;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ThrGLabel))] private int thrG = 120;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ThrBLabel))] private int thrB = 65;

    public string ThrRLabel => $"THR_R: {ThrR}";
    public string ThrGLabel => $"THR_G: {ThrG}";
    public string ThrBLabel => $"THR_B: {ThrB}";

    // NOTE: Avalonia NumericUpDown binds best to decimal.
    // If we keep int here, binding often fails and controls fall back to Minimum (0/1),
    // which is exactly what you saw in the screenshot.

    // ROI border1
    [ObservableProperty] private decimal roiX = 200;
    [ObservableProperty] private decimal roiY = 400;
    [ObservableProperty] private decimal roiW = 1100;
    [ObservableProperty] private decimal roiH = 450;

    // Advanced
    [ObservableProperty] private decimal maxPosSearchWidthPx = 250;
    [ObservableProperty] private decimal maxPosScale = 1.08m;
    [ObservableProperty] private decimal maxPosExtraOffsetPx = 0;

    [ObservableProperty] private decimal tmpOffsetX = 50;
    [ObservableProperty] private decimal tmpOffsetY = 30;
    [ObservableProperty] private decimal tmpW = 130;
    [ObservableProperty] private decimal tmpH = 100;
    [ObservableProperty] private bool tmpUseAbsStart = true;

    [ObservableProperty] private decimal regressionResidualThrPx = 1.0m;

    [ObservableProperty] private decimal settlementThrPx = 2.0m;
    [ObservableProperty] private decimal settlementLen = 10;
    [ObservableProperty] private decimal settlementOffset = 5;

    // Rendered debug panels
    [ObservableProperty] private Bitmap? visionBmpOriginalOverlay;
    [ObservableProperty] private Bitmap? visionBmpMatlab;
    [ObservableProperty] private Bitmap? visionBmpMask;
    [ObservableProperty] private Bitmap? visionBmpFiltered;

    [ObservableProperty] private string visionResultText = "Výsledek: n/a";
    [ObservableProperty] private string visionDiagText = "";

    public MainWindowViewModel()
    {
        _userSettingsPath = UserAppSettingsStore.GetUserSettingsPath();
        _userSettings = UserAppSettingsStore.LoadOrDefault(_userSettingsPath);

        Settings = new SettingsViewModel(_userSettingsPath);

        CurrentView = new DashboardView { DataContext = Dashboard };

        _ = Task.Run(async () =>
        {
            try { await EngineHost.StartAsync(userAppsettingsPath: _userSettingsPath, ct: _cts.Token); }
            catch { }
        });

        // initial side from settings
        var def = (_userSettings.Vision.SelectedSideDefault ?? "Left").Trim();
        _activeSide = def.Equals("Right", StringComparison.OrdinalIgnoreCase) ? SideId.Right : SideId.Left;

        _suppressSideSwitch = true;
        VisionIsLeft = _activeSide == SideId.Left;
        VisionIsRight = _activeSide == SideId.Right;
        _suppressSideSwitch = false;

        VisionStatusText = $"Vybráno: {_activeSide}";

        // load per-side settings into UI
        LoadUiFromSideSettings(GetSideSettings(_activeSide));

        // UI refresh interval from settings
        var uiMs = _userSettings.Vision.UiRefreshMs;
        if (uiMs < 20) uiMs = 100;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(uiMs) };
        _timer.Tick += (_, _) => RefreshSnapshot();
        _timer.Start();
    }

    // ===== navigation =====
    [RelayCommand] private void ShowDashboard() => CurrentView = new DashboardView { DataContext = Dashboard };
    [RelayCommand] private void ShowVision() => CurrentView = new VisionView { DataContext = this };
    [RelayCommand] private void ShowCameras() => CurrentView = new CamerasView { DataContext = this };
    [RelayCommand] private void ShowRegPlc() => CurrentView = new RegPlcView { DataContext = this };
    [RelayCommand] private void ShowSettings() => CurrentView = new SettingsView { DataContext = Settings };

    // ===== mode / plc =====
    [RelayCommand]
    private void ToggleAuto()
    {
        var st = EngineHost.State;
        if (st is null) return;

        st.Mode = st.Mode == ControlMode.Auto ? ControlMode.Manual : ControlMode.Auto;

        _suppressModeApply = true;
        ModeIndex = st.Mode switch
        {
            ControlMode.Auto => 1,
            ControlMode.AutoHold => 2,
            _ => 0
        };
        _suppressModeApply = false;
    }

    [RelayCommand] private void ResetHandshake() => EngineHost.State?.RequestResetHandshake();

    // ===== cameras =====
    [RelayCommand] private Task SelectLeftImage() => PickImageAsync(isLeft: true, injectToEngine: true);
    [RelayCommand] private Task SelectRightImage() => PickImageAsync(isLeft: false, injectToEngine: true);

    [RelayCommand]
    private void ClearImages()
    {
        LeftBitmap?.Dispose();
        RightBitmap?.Dispose();
        LeftBitmap = null;
        RightBitmap = null;

        LeftImagePath = "n/a";
        RightImagePath = "n/a";

        _leftRaw = null;
        _rightRaw = null;
    }

    // ===== vision verify =====
    [RelayCommand]
    private async Task VisionLoadImage()
    {
        // IMPORTANT:
        // Verification panel should NOT inject images into the backend orchestrator,
        // otherwise you see "TEST LEFT/RIGHT computed" and composed L/R logs.
        await PickImageAsync(isLeft: _activeSide == SideId.Left, injectToEngine: false);
        RunVisionVerify(autoRoi: false);
    }

    [RelayCommand] private void VisionRecompute() => RunVisionVerify(autoRoi: false);
    [RelayCommand] private void VisionAutoRoi() => RunVisionVerify(autoRoi: true);

    [RelayCommand]
    private void VisionResetThresholds()
    {
        var def = new VisionSideSettings();
        ThrR = def.Thresholds.R;
        ThrG = def.Thresholds.G;
        ThrB = def.Thresholds.B;

        PersistActiveVisionSettings(saveToDisk: true);
        RunVisionVerify(autoRoi: false);
    }

    [RelayCommand]
    private void VisionSaveSettings()
    {
        PersistActiveVisionSettings(saveToDisk: true);
        VisionStatusText = $"Uloženo: {_activeSide}";
    }

    private void SwitchVisionSide(SideId next)
    {
        if (next == _activeSide) return;

        // save current side first
        PersistActiveVisionSettings(saveToDisk: true);

        _suppressSideSwitch = true;
        VisionIsLeft = next == SideId.Left;
        VisionIsRight = next == SideId.Right;
        _suppressSideSwitch = false;

        _activeSide = next;
        _userSettings.Vision.SelectedSideDefault = next == SideId.Right ? "Right" : "Left";
        SaveUserSettings();

        LoadUiFromSideSettings(GetSideSettings(_activeSide));
        VisionStatusText = $"Vybráno: {_activeSide}";
    }

    private VisionSideSettings GetSideSettings(SideId side)
    {
        _userSettings.Vision.Left ??= new VisionSideSettings();
        _userSettings.Vision.Right ??= new VisionSideSettings();

        return side == SideId.Left ? _userSettings.Vision.Left : _userSettings.Vision.Right;
    }

    private void LoadUiFromSideSettings(VisionSideSettings s)
    {
        ThrR = Math.Clamp(s.Thresholds.R, 0, 255);
        ThrG = Math.Clamp(s.Thresholds.G, 0, 255);
        ThrB = Math.Clamp(s.Thresholds.B, 0, 255);

        RoiX = Math.Max(0, s.RoiBorder1.X);
        RoiY = Math.Max(0, s.RoiBorder1.Y);
        RoiW = Math.Max(1, s.RoiBorder1.W);
        RoiH = Math.Max(1, s.RoiBorder1.H);

        MaxPosSearchWidthPx = Math.Max(1, s.MaxPos.SearchWidthPx);
        MaxPosScale = (decimal)s.MaxPos.Scale;
        MaxPosExtraOffsetPx = s.MaxPos.ExtraOffsetPx;

        TmpOffsetX = s.TmpRect.OffsetX;
        TmpOffsetY = s.TmpRect.OffsetY;
        TmpW = Math.Max(1, s.TmpRect.Width);
        TmpH = Math.Max(1, s.TmpRect.Height);
        TmpUseAbsStart = s.TmpRect.UseAbsStart;

        RegressionResidualThrPx = (decimal)s.Regression.ResidualThrPx;

        SettlementThrPx = (decimal)s.Settlement.ThrPx;
        SettlementLen = Math.Max(1, s.Settlement.Len);
        SettlementOffset = s.Settlement.Offset;
    }

    private static int ToInt(decimal v)
    {
        if (v > int.MaxValue) return int.MaxValue;
        if (v < int.MinValue) return int.MinValue;
        return (int)Math.Round(v);
    }

    private void PersistActiveVisionSettings(bool saveToDisk)
    {
        var s = GetSideSettings(_activeSide);

        s.Thresholds.R = Math.Clamp(ThrR, 0, 255);
        s.Thresholds.G = Math.Clamp(ThrG, 0, 255);
        s.Thresholds.B = Math.Clamp(ThrB, 0, 255);

        s.RoiBorder1.X = Math.Max(0, ToInt(RoiX));
        s.RoiBorder1.Y = Math.Max(0, ToInt(RoiY));
        s.RoiBorder1.W = Math.Max(1, ToInt(RoiW));
        s.RoiBorder1.H = Math.Max(1, ToInt(RoiH));

        s.MaxPos.SearchWidthPx = Math.Max(1, ToInt(MaxPosSearchWidthPx));
        s.MaxPos.Scale = (double)MaxPosScale;
        s.MaxPos.ExtraOffsetPx = ToInt(MaxPosExtraOffsetPx);

        s.TmpRect.OffsetX = ToInt(TmpOffsetX);
        s.TmpRect.OffsetY = ToInt(TmpOffsetY);
        s.TmpRect.Width = Math.Max(1, ToInt(TmpW));
        s.TmpRect.Height = Math.Max(1, ToInt(TmpH));
        s.TmpRect.UseAbsStart = TmpUseAbsStart;

        s.Regression.ResidualThrPx = (double)RegressionResidualThrPx;

        s.Settlement.ThrPx = (double)SettlementThrPx;
        s.Settlement.Len = Math.Max(1, ToInt(SettlementLen));
        s.Settlement.Offset = ToInt(SettlementOffset);

        if (saveToDisk)
            SaveUserSettings();
    }

    private void SaveUserSettings()
    {
        var merged = UserAppSettingsStore.LoadOrDefault(_userSettingsPath);
        merged.Plc = _userSettings.Plc;
        merged.Vision = _userSettings.Vision;
        UserAppSettingsStore.Save(merged, _userSettingsPath);
        _userSettings = merged;
    }

    private void ApplyModeFromIndex(int idx)
    {
        var st = EngineHost.State;
        if (st is null) return;

        st.Mode = idx switch
        {
            1 => ControlMode.Auto,
            2 => ControlMode.AutoHold,
            _ => ControlMode.Manual
        };
    }

    private void RefreshSnapshot()
    {
        var st = EngineHost.State;
        if (st is null) return;

        var snap = st.Snapshot();

        Dashboard.UpdateFromSnapshot(snap);
        PlcText = Dashboard.PlcText;

        var idx = snap.Mode switch { ControlMode.Auto => 1, ControlMode.AutoHold => 2, _ => 0 };
        if (idx != ModeIndex)
        {
            _suppressModeApply = true;
            ModeIndex = idx;
            _suppressModeApply = false;
        }

        LogLines.Clear();
        foreach (var line in snap.LastMessages)
            LogLines.Add(line);
    }

    private void RunVisionVerify(bool autoRoi)
    {
        var raw = _activeSide == SideId.Left ? _leftRaw : _rightRaw;
        if (raw is null || raw.Length == 0)
        {
            VisionResultText = "Výsledek: n/a (nejdřív načti obrázek pro vybranou stranu)";
            VisionDiagText = "";
            return;
        }

        // Use current UI properties for active side
        PersistActiveVisionSettings(saveToDisk: false);

        var sideSettings = GetSideSettings(_activeSide);
        var outp = VisionVerifyEngine.Run(raw, _activeSide, sideSettings, autoRoi);

        // Apply auto-ROI result back into UI + settings
        RoiX = outp.RoiX;
        RoiY = outp.RoiY;
        RoiW = outp.RoiW;
        RoiH = outp.RoiH;

        if (autoRoi)
            PersistActiveVisionSettings(saveToDisk: true);

        VisionResultText = outp.Ok
            ? $"Výsledek: gapPx={(double.IsNaN(outp.GapPx) ? "NA" : outp.GapPx.ToString("0.##"))}, Q={outp.Quality:0.00}"
            : $"Výsledek: FAIL ({outp.Diagnostic})";

        VisionDiagText = outp.Diagnostics?.DiagnosticText ?? outp.Diagnostic;

        SetBitmapProperty(nameof(VisionBmpOriginalOverlay), outp.PngOriginalOverlay);
        SetBitmapProperty(nameof(VisionBmpMatlab), outp.PngMatlabLike);
        SetBitmapProperty(nameof(VisionBmpMask), outp.PngBinaryMask);
        SetBitmapProperty(nameof(VisionBmpFiltered), outp.PngFiltered);

        // persist on recompute so side switching remembers latest tuning
        PersistActiveVisionSettings(saveToDisk: true);
    }

    private void SetBitmapProperty(string propName, byte[] png)
    {
        var bmp = LoadBitmapOrNull(png);

        switch (propName)
        {
            case nameof(VisionBmpOriginalOverlay):
            {
                var old = VisionBmpOriginalOverlay;
                VisionBmpOriginalOverlay = bmp;
                old?.Dispose();
                break;
            }
            case nameof(VisionBmpMatlab):
            {
                var old = VisionBmpMatlab;
                VisionBmpMatlab = bmp;
                old?.Dispose();
                break;
            }
            case nameof(VisionBmpMask):
            {
                var old = VisionBmpMask;
                VisionBmpMask = bmp;
                old?.Dispose();
                break;
            }
            case nameof(VisionBmpFiltered):
            {
                var old = VisionBmpFiltered;
                VisionBmpFiltered = bmp;
                old?.Dispose();
                break;
            }
        }
    }

    private static Bitmap? LoadBitmapOrNull(byte[] png)
    {
        if (png is null || png.Length == 0) return null;
        using var ms = new MemoryStream(png);
        return new Bitmap(ms);
    }

    private async Task PickImageAsync(bool isLeft, bool injectToEngine)
    {
        try
        {
            var top = TryGetTopLevel();
            if (top?.StorageProvider is null) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = isLeft ? "Vyber Left obrázek" : "Vyber Right obrázek",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.tif", "*.tiff"] }
                ]
            });

            if (files is null || files.Count == 0) return;

            var path = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

            await using (var fs = File.OpenRead(path))
            {
                var bmp = new Bitmap(fs);
                if (isLeft)
                {
                    var old = LeftBitmap;
                    LeftBitmap = bmp;
                    old?.Dispose();
                    LeftImagePath = path;
                }
                else
                {
                    var old = RightBitmap;
                    RightBitmap = bmp;
                    old?.Dispose();
                    RightImagePath = path;
                }
            }

            var raw = File.ReadAllBytes(path);
            if (isLeft) _leftRaw = raw;
            else _rightRaw = raw;

            if (!injectToEngine)
                return;

            var st = EngineHost.State;
            if (st is not null)
            {
                var frame = new Frame(
                    Camera: isLeft ? CameraId.Left : CameraId.Right,
                    Timestamp: DateTimeOffset.UtcNow,
                    BgrBytes: raw,
                    Width: 0,
                    Height: 0,
                    StrideBytes: 0
                );

                if (isLeft) st.SetTestFrameLeft(frame);
                else st.SetTestFrameRight(frame);
            }
        }
        catch (Exception ex)
        {
            EngineHost.State?.AddMsg("File pick error: " + ex.Message);
        }
    }

    private static TopLevel? TryGetTopLevel()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            return desktop.MainWindow;
        return null;
    }
}
