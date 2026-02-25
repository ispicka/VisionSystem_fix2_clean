using System.Threading;
using System.Threading.Tasks;
using Vision.Core;

namespace Vision.Service.Services;

/// <summary>
/// Placeholder per-side detector. Replace with real VisionProcessor.
/// </summary>
public sealed class PlaceholderSideGapDetector : ISideGapDetector
{
    private readonly SideId _side;

    public PlaceholderSideGapDetector(SideId side) => _side = side;

    public Task<SideGapResult> ComputeAsync(Frame frame, CancellationToken ct)
    {
        // TODO: replace with real computation using frame.BgrBytes / decoding.
        // Dummy values so UI shows something.
        var now = frame.Timestamp;
        var gapMm = _side == SideId.Left ? 2.00 : 2.10;
        var q = 1.0;
        return Task.FromResult(new SideGapResult(now, _side, gapMm, q, "placeholder-side"));
    }
}
