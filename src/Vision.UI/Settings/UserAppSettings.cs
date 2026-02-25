using Vision.Core;

namespace Vision.UI.Settings;

/// <summary>
/// User-editable app settings persisted to a JSON file (per-user).
/// Loaded as extra configuration source on startup (override over appsettings.json defaults).
/// </summary>
public sealed class UserAppSettings
{
    public PlcSection Plc { get; set; } = new();
    public VisionSection Vision { get; set; } = new();

    public sealed class PlcSection
    {
        public string Ip { get; set; } = "192.168.0.10";
        public short Rack { get; set; } = 0;
        public short Slot { get; set; } = 2;

        /// <summary>DB number containing ReservedForPublic (bytes 114..127). In Elvac spec this is DB1121.</summary>
        public int DbNumber { get; set; } = 1121;

        /// <summary>PC-side handshake timings (ms). Stored under Plc:Timings in JSON.</summary>
        public PlcHandshakeTimings Timings { get; set; } = new();
    }

    public sealed class VisionSection
    {
        public string SelectedSideDefault { get; set; } = "Left";
        public int UiRefreshMs { get; set; } = 100;

        public VisionSideSettings Left { get; set; } = new();
        public VisionSideSettings Right { get; set; } = new();
    }
}
