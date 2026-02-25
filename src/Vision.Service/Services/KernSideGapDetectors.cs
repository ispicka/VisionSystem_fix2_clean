using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using Vision.Core;

namespace Vision.Service.Services;

/// <summary>
/// Real per-side detectors based on KernLaserGapAlgorithm.
/// GapMm currently carries GapPx (mm calibration is added later).
/// </summary>
public sealed class KernLeftGapDetector : ILeftGapDetector
{
    private readonly KernLaserGapAlgorithm _algo = new();
    private readonly VisionSideSettings _settings;

    public KernLeftGapDetector() : this(new VisionSideSettings()) { }

    public KernLeftGapDetector(VisionSideSettings settings)
    {
        _settings = settings ?? new VisionSideSettings();
    }

    // Backwards compatible constructor (legacy thr-only)
    public KernLeftGapDetector(int thrR, int thrG, int thrB) : this(new VisionSideSettings())
    {
        _settings.Thresholds.R = thrR;
        _settings.Thresholds.G = thrG;
        _settings.Thresholds.B = thrB;
    }

    public Task<SideGapResult> ComputeAsync(Frame frame, CancellationToken ct)
    {
        using var mat = FrameMatFactory.ToBgrMat(frame);
        var r = _algo.ComputeGapPx(mat, _settings, SideId.Left);
        return Task.FromResult(new SideGapResult(frame.Timestamp, SideId.Left, r.GapPx, r.Quality, "LEFT | " + r.Diagnostic));
    }
}

public sealed class KernRightGapDetector : IRightGapDetector
{
    private readonly KernLaserGapAlgorithm _algo = new();
    private readonly VisionSideSettings _settings;

    public KernRightGapDetector() : this(new VisionSideSettings()) { }

    public KernRightGapDetector(VisionSideSettings settings)
    {
        _settings = settings ?? new VisionSideSettings();
    }

    // Backwards compatible constructor (legacy thr-only)
    public KernRightGapDetector(int thrR, int thrG, int thrB) : this(new VisionSideSettings())
    {
        _settings.Thresholds.R = thrR;
        _settings.Thresholds.G = thrG;
        _settings.Thresholds.B = thrB;
    }

    public Task<SideGapResult> ComputeAsync(Frame frame, CancellationToken ct)
    {
        using var mat = FrameMatFactory.ToBgrMat(frame);
        var r = _algo.ComputeGapPx(mat, _settings, SideId.Right);
        return Task.FromResult(new SideGapResult(frame.Timestamp, SideId.Right, r.GapPx, r.Quality, "RIGHT | " + r.Diagnostic));
    }
}

/// <summary>
/// Creates an OpenCvSharp Mat from our Frame.
/// Supports 2 input modes:
/// 1) Encoded image bytes (Width/Height/StrideBytes == 0) -> decoded via Mat.FromImageData
/// 2) Raw BGR buffer (Width/Height/StrideBytes set)
/// </summary>
internal static class FrameMatFactory
{
    public static Mat ToBgrMat(Frame frame)
    {
        if (frame.BgrBytes is null || frame.BgrBytes.Length == 0)
            return new Mat();

        // Encoded (test mode): decode JPG/PNG/etc.
        if (frame.Width <= 0 || frame.Height <= 0 || frame.StrideBytes <= 0)
        {
            return Mat.FromImageData(frame.BgrBytes, ImreadModes.Color);
        }

        // Raw BGR (not used in PC test mode yet; kept for RPI)
        int width = frame.Width;
        int height = frame.Height;
        int stride = frame.StrideBytes;
        int rowBytes = width * 3;

        var mat = new Mat(height, width, MatType.CV_8UC3);

        for (int y = 0; y < height; y++)
        {
            int srcOffset = y * stride;
            if (srcOffset + rowBytes > frame.BgrBytes.Length) break;
            var dstPtr = mat.Ptr(y);
            System.Runtime.InteropServices.Marshal.Copy(frame.BgrBytes, srcOffset, dstPtr, rowBytes);
        }

        return mat;
    }
}
