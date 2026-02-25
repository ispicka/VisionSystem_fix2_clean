namespace Vision.Core;

/// <summary>
/// Persistable vision settings. Stored per-side (Left/Right) because the laser color differs.
/// These types are plain POCOs so they can be serialized to JSON (appsettings.user.json).
/// </summary>
public sealed class VisionSideSettings
{
    public ThresholdSettings Thresholds { get; set; } = new();
    public RoiRect RoiBorder1 { get; set; } = new(200, 400, 1100, 450);

    /// <summary>Parameters used to find the start of the second regression (border2).</summary>
    public MaxPosSettings MaxPos { get; set; } = new();

    /// <summary>Crop around intersection (tmpRect in legacy code).</summary>
    public TmpRectSettings TmpRect { get; set; } = new();

    public RegressionSettings Regression { get; set; } = new();
    public SettlementSettings Settlement { get; set; } = new();
}

public sealed class ThresholdSettings
{
    public int R { get; set; } = 40;
    public int G { get; set; } = 120;
    public int B { get; set; } = 65;
}

/// <summary>
/// Simple integer ROI rectangle (global image coordinates).
/// </summary>
public sealed class RoiRect
{
    public RoiRect() { }

    public RoiRect(int x, int y, int w, int h)
    {
        X = x; Y = y; W = w; H = h;
    }

    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
}

public sealed class MaxPosSettings
{
    /// <summary>Width of the search window in X for max-position histogram (legacy: 250).</summary>
    public int SearchWidthPx { get; set; } = 250;

    /// <summary>Legacy MATLAB correction scale (legacy: 1.08).</summary>
    public double Scale { get; set; } = 1.08;

    /// <summary>Extra pixel offset added after scaling (legacy: often 0; you wanted “50”-like constants here).</summary>
    public int ExtraOffsetPx { get; set; } = 0;
}

public sealed class TmpRectSettings
{
    public int OffsetX { get; set; } = 50;
    public int OffsetY { get; set; } = 30;
    public int Width { get; set; } = 130;
    public int Height { get; set; } = 100;

    /// <summary>Legacy behavior: abs(cx - OffsetX), abs(cy - OffsetY).</summary>
    public bool UseAbsStart { get; set; } = true;
}

public sealed class RegressionSettings
{
    /// <summary>Outlier rejection threshold in pixels (legacy: 1.0).</summary>
    public double ResidualThrPx { get; set; } = 1.0;
}

public sealed class SettlementSettings
{
    /// <summary>Threshold for |dSmooth| to consider "settled" (legacy: 2.0).</summary>
    public double ThrPx { get; set; } = 2.0;

    /// <summary>Number of consecutive samples under threshold (legacy: 10).</summary>
    public int Len { get; set; } = 10;

    /// <summary>Start search offset from intersection (legacy: 5).</summary>
    public int Offset { get; set; } = 5;
}
