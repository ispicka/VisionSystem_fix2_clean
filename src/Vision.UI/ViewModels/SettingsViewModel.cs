using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vision.Core;
using Vision.UI.Services;
using Vision.UI.Settings;

namespace Vision.UI.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly string _path;

    // PLC
    [ObservableProperty] private string plcIp = "192.168.0.10";
    [ObservableProperty] private short plcRack = 0;
    [ObservableProperty] private short plcSlot = 2;
    [ObservableProperty] private int plcDbNumber = 1121;

    // Handshake timings (ms)
    [ObservableProperty] private int resetPulseMs = 120;
    [ObservableProperty] private int pollMs = 20;
    [ObservableProperty] private int waitPlcReadyMs = 5000;
    [ObservableProperty] private int waitAckMs = 800;
    [ObservableProperty] private int waitDoneMs = 2500;
    [ObservableProperty] private int pcWatchdogMs = 4000;
    [ObservableProperty] private int watchdogSafetyMarginMs = 1000;

    // Handshake flags
    [ObservableProperty] private bool pulseResetAtStart = true;
    [ObservableProperty] private bool sendResetAfterFinish = true;
    [ObservableProperty] private bool modeAutoAllowed = false;

    [ObservableProperty] private string statusText = "";

    public SettingsViewModel(string? settingsPath = null)
    {
        _path = settingsPath ?? UserAppSettingsStore.GetUserSettingsPath();
        Load();
    }

    [RelayCommand]
    private void Reload()
    {
        Load();
        StatusText = "Načteno.";
    }

    [RelayCommand]
    private void Save()
    {
        try
        {
            var s = new UserAppSettings
            {
                Plc = new UserAppSettings.PlcSection
                {
                    Ip = PlcIp?.Trim() ?? "",
                    Rack = PlcRack,
                    Slot = PlcSlot,
                    DbNumber = PlcDbNumber,
                    Timings = new PlcHandshakeTimings
                    {
                        ResetPulseMs = ResetPulseMs,
                        PollMs = PollMs,
                        WaitPlcReadyMs = WaitPlcReadyMs,
                        WaitAckMs = WaitAckMs,
                        WaitDoneMs = WaitDoneMs,
                        PcWatchdogMs = PcWatchdogMs,
                        WatchdogSafetyMarginMs = WatchdogSafetyMarginMs,
                        PulseResetAtStart = PulseResetAtStart,
                        SendResetAfterFinish = SendResetAfterFinish,
                        ModeAutoAllowed = ModeAutoAllowed
                    }
                }
            };

            UserAppSettingsStore.Save(s, _path);
            StatusText = $"Uloženo: {_path}";
        }
        catch (Exception ex)
        {
            StatusText = "Chyba uložení: " + ex.Message;
        }
    }

    /// <summary>
    /// Save and restart backend engine so new PLC settings apply immediately.
    /// If you don't need immediate apply, use Save only.
    /// </summary>
    [RelayCommand]
    private async Task SaveAndApplyAsync()
    {
        Save();

        try
        {
            StatusText = "Restartuji engine...";
            await EngineHost.StopAsync(CancellationToken.None);
            await EngineHost.StartAsync(userAppsettingsPath: _path, ct: CancellationToken.None);
            StatusText = "Hotovo. Nové nastavení použito.";
        }
        catch (Exception ex)
        {
            StatusText = "Chyba restartu engine: " + ex.Message;
        }
    }

    private void Load()
    {
        var s = UserAppSettingsStore.LoadOrDefault(_path);
        PlcIp = s.Plc.Ip;
        PlcRack = s.Plc.Rack;
        PlcSlot = s.Plc.Slot;
        PlcDbNumber = s.Plc.DbNumber;

        var t = s.Plc.Timings ?? new PlcHandshakeTimings();
        ResetPulseMs = t.ResetPulseMs;
        PollMs = t.PollMs;
        WaitPlcReadyMs = t.WaitPlcReadyMs;
        WaitAckMs = t.WaitAckMs;
        WaitDoneMs = t.WaitDoneMs;
        PcWatchdogMs = t.PcWatchdogMs;
        WatchdogSafetyMarginMs = t.WatchdogSafetyMarginMs;
        PulseResetAtStart = t.PulseResetAtStart;
        SendResetAfterFinish = t.SendResetAfterFinish;
        ModeAutoAllowed = t.ModeAutoAllowed;
    }
}
