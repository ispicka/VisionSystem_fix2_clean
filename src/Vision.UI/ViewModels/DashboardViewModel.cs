using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vision.Core;
using Vision.UI.Services;

namespace Vision.UI.ViewModels;

public partial class DashboardViewModel : ObservableObject
{
    [ObservableProperty] private string leftGapText = "L gap: n/a";
    [ObservableProperty] private string rightGapText = "R gap: n/a";
    [ObservableProperty] private string leftQualityText = "Q: n/a";
    [ObservableProperty] private string rightQualityText = "Q: n/a";

    [ObservableProperty] private string camLeftText = "CamL: n/a";
    [ObservableProperty] private string camRightText = "CamR: n/a";

    [ObservableProperty] private string plcText = "PLC: n/a";

    [ObservableProperty] private string plcReadyText = "Ready: -";
    [ObservableProperty] private string plcAckText = "Ack: -";
    [ObservableProperty] private string plcBusyText = "Busy: -";
    [ObservableProperty] private string plcDoneText = "Done: -";
    [ObservableProperty] private string plcNokText = "NOK: -";
    [ObservableProperty] private string plcTimeoutText = "Timeout: -";
    [ObservableProperty] private string plcConflictText = "Conflict: -";

    [ObservableProperty] private string lastActionText = "Last: n/a";

    public void UpdateFromSnapshot(SystemSnapshot snap)
    {
        if (snap.LastGap is not null)
        {
            LeftGapText = $"L gap: {snap.LastGap.LeftGapMm:F2}";
            RightGapText = $"R gap: {snap.LastGap.RightGapMm:F2}";
            LeftQualityText = $"Q: {snap.LastGap.Quality:F2}";
            RightQualityText = $"Q: {snap.LastGap.Quality:F2}";
        }
        else
        {
            LeftGapText = "L gap: n/a";
            RightGapText = "R gap: n/a";
            LeftQualityText = "Q: n/a";
            RightQualityText = "Q: n/a";
        }

        PlcText = snap.Plc.Connected ? "PLC: Connected" : "PLC: Disconnected";
        PlcReadyText = $"Ready: {(snap.Plc.PlcReady ? "1" : "0")}";
        PlcAckText = $"Ack: {(snap.Plc.Ack ? "1" : "0")}";
        PlcBusyText = $"Busy: {(snap.Plc.Busy ? "1" : "0")}";
        PlcDoneText = $"Done: {(snap.Plc.Done ? "1" : "0")}";
        PlcNokText = $"NOK: {(snap.Plc.Nok ? "1" : "0")}";
        PlcTimeoutText = $"Timeout: {(snap.Plc.Timeout ? "1" : "0")}";
        PlcConflictText = $"Conflict: {(snap.Plc.Conflict ? "1" : "0")}";

        LastActionText = snap.LastAction is null ? "Last: n/a" : $"Last: {snap.LastAction.Action}";

        CamLeftText = snap.CamLeft.Connected ? "CamL: OK" : "CamL: n/a";
        CamRightText = snap.CamRight.Connected ? "CamR: OK" : "CamR: n/a";
    }

    [RelayCommand] private void ManualLeftPlus() => ManualStep(SideId.Left, StepAction.LeftPlus);
    [RelayCommand] private void ManualLeftMinus() => ManualStep(SideId.Left, StepAction.LeftMinus);
    [RelayCommand] private void ManualRightPlus() => ManualStep(SideId.Right, StepAction.RightPlus);
    [RelayCommand] private void ManualRightMinus() => ManualStep(SideId.Right, StepAction.RightMinus);

    private static void ManualStep(SideId side, StepAction action)
    {
        var st = EngineHost.State;
        if (st is null) return;
        st.RequestManualStep(new StepCommand(DateTimeOffset.UtcNow, side, action, 1, "UI manual"));
    }
}
