using System;

namespace Vision.Core;

/// <summary>
/// PC-side handshake timings for Elvac PLC correction protocol.
///
/// All values are in milliseconds unless stated otherwise.
/// These settings are meant to be user-configurable (UI + appsettings.user.json).
/// </summary>
public sealed class PlcHandshakeTimings
{
    /// <summary>Reset pulse width (DBX114.7).</summary>
    public int ResetPulseMs { get; set; } = 120;

    /// <summary>Polling interval for PLC Refresh loop.</summary>
    public int PollMs { get; set; } = 20;

    /// <summary>Max time to wait for Enable=1 and PlcReady=1 before starting Req.</summary>
    public int WaitPlcReadyMs { get; set; } = 5000;

    /// <summary>Max time from Req=1 to Ack=1.</summary>
    public int WaitAckMs { get; set; } = 800;

    /// <summary>Max time from Ack=1 to Done=1.</summary>
    public int WaitDoneMs { get; set; } = 2500;

    /// <summary>
    /// PC watchdog for the whole transaction. Must be longer than PLC watchdog (~2s).
    /// If PLC provides ReqTimeoutMs (DBD124), the implementation will ensure
    /// PcWatchdogMs is at least ReqTimeoutMs + WatchdogSafetyMarginMs.
    /// </summary>
    public int PcWatchdogMs { get; set; } = 4000;

    /// <summary>Safety margin added on top of PLC ReqTimeoutMs.</summary>
    public int WatchdogSafetyMarginMs { get; set; } = 1000;

    /// <summary>Send Reset pulse at the start of each transaction (recommended).</summary>
    public bool PulseResetAtStart { get; set; } = true;

    /// <summary>Send Reset pulse after Done/error to clear latched flags (recommended).</summary>
    public bool SendResetAfterFinish { get; set; } = true;

    /// <summary>
    /// DBX114.2 – PC declares it wants correction even during AutoRun.
    /// Keep false unless you explicitly want to allow this.
    /// </summary>
    public bool ModeAutoAllowed { get; set; } = false;

    public PlcHandshakeTimings Clone() => (PlcHandshakeTimings)MemberwiseClone();
}
