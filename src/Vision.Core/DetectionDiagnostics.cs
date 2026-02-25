namespace Vision.Core;

/// <summary>
/// Lightweight geometry / diagnostics model produced by the vision algorithm.
/// OpenCV-free (lives in Vision.Core).
/// </summary>
public readonly record struct PointD(double X, double Y);

/// <summary>
/// Line in form y = A*x + B.
/// </summary>
public sealed record LineAb(
    double A,
    double B,
    int N,
    string? Note = null
);

/// <summary>
/// Diagnostics for one detection variant.
/// </summary>
public sealed record AlgoDiagnostics(
    bool Ok,
    double GapPx,
    double Quality,
    PointD? ContactPointGlobal,
    PointD? ResultPointGlobal,
    int? ResultIndexCrop,
    string? Note = null
);

/// <summary>
/// Full diagnostics used for UI overlays and per-step debugging.
/// Coordinates are GLOBAL unless noted.
/// </summary>
public sealed record DetectionDiagnostics(
    SideId Side,
    RoiRect Border1,
    RoiRect Border2,
    RoiRect TmpRect,
    int MaximumPositionY,
    LineAb Line1,
    LineAb Line2,
    PointD IntersectionGlobal,
    AlgoDiagnostics Matlab,
    AlgoDiagnostics Filtered,
    string DiagnosticText
);
