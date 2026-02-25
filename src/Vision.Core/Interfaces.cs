using System.Threading;
using System.Threading.Tasks;

namespace Vision.Core;

public interface IGapDetector
{
    // Legacy/placeholder: dual camera
    Task<GapResult> ComputeAsync(Frame left, Frame right, CancellationToken ct);
}

public interface ISideGapDetector
{
    // per-side compute
    Task<SideGapResult> ComputeAsync(Frame frame, CancellationToken ct);
}

// Named per-side interfaces (prevents DI ambiguity)
public interface ILeftGapDetector : ISideGapDetector { }
public interface IRightGapDetector : ISideGapDetector { }

public interface IController
{
    ControlAction Compute(GapResult gap, SystemSnapshot snapshot);
}
