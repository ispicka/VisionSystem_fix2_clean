using System;
using OpenCvSharp;
using Vision.Core;

namespace Vision.Service.Services;

/// <summary>
/// Kernel laser-gap algorithm (ported from the legacy MATLAB/C# prototype).
/// Produces both numeric result and diagnostics for overlays.
/// </summary>
public sealed class KernLaserGapAlgorithm
{
    // Default ROI (if UI does not provide override)
    private static readonly Rect BORDER1_DEFAULT = new Rect(200, 400, 1100, 450);

    private const int SG_WIN = 7;
    private const int SG_HALF = 3;

    public sealed record Result(
        bool Ok,
        double GapPx,
        double Quality,
        string Diagnostic,
        double XIntersection,
        double YIntersection,
        int? SettleIndexCrop,
        int? XRealGlobal,
        DetectionDiagnostics? Diagnostics = null
    );

    /// <summary>
    /// Backward-compatible overload (old code path).
    /// </summary>
    public Result ComputeGapPx(Mat frameBgr, int thrR, int thrG, int thrB, Rect? border1Override = null)
    {
        var s = new VisionSideSettings();
        s.Thresholds.R = thrR;
        s.Thresholds.G = thrG;
        s.Thresholds.B = thrB;

        if (border1Override is { } r)
        {
            s.RoiBorder1.X = r.X;
            s.RoiBorder1.Y = r.Y;
            s.RoiBorder1.W = r.Width;
            s.RoiBorder1.H = r.Height;
        }

        return ComputeGapPx(frameBgr, s, SideId.Left);
    }

    public Result ComputeGapPx(Mat frameBgr, VisionSideSettings settings, SideId side)
    {
        if (frameBgr is null || frameBgr.Empty())
            return new Result(false, double.NaN, 0.0, "Empty frame", double.NaN, double.NaN, null, null, null);

        settings ??= new VisionSideSettings();

        try
        {
            int dimX = frameBgr.Cols;
            int dimY = frameBgr.Rows;

            int thrR = Math.Clamp(settings.Thresholds?.R ?? 0, 0, 255);
            int thrG = Math.Clamp(settings.Thresholds?.G ?? 0, 0, 255);
            int thrB = Math.Clamp(settings.Thresholds?.B ?? 0, 0, 255);

            var roi = settings.RoiBorder1 ?? new RoiRect(200, 400, 1100, 450);
            var border1 = ClipRect(new Rect(roi.X, roi.Y, roi.W, roi.H), dimX, dimY);
            if (border1.Width < 5 || border1.Height < 5)
                border1 = ClipRect(BORDER1_DEFAULT, dimX, dimY);

            int border2Width = Math.Clamp(settings.MaxPos?.SearchWidthPx ?? 250, 1, dimX);
            double regresThrPx = settings.Regression?.ResidualThrPx ?? 1.0;

            double maxPosScale = settings.MaxPos?.Scale ?? 1.0;
            int maxPosExtra = settings.MaxPos?.ExtraOffsetPx ?? 0;

            var tmp = settings.TmpRect ?? new TmpRectSettings();
            int tmpOffsetX = tmp.OffsetX;
            int tmpOffsetY = tmp.OffsetY;
            int tmpW = Math.Max(1, tmp.Width);
            int tmpH = Math.Max(1, tmp.Height);
            bool tmpUseAbs = tmp.UseAbsStart;

            var settle = settings.Settlement ?? new SettlementSettings();
            double settleThrPx = settle.ThrPx;
            int settleLen = Math.Max(1, settle.Len);
            int settleOffset = settle.Offset;

            Cv2.Split(frameBgr, out Mat[] ch); // B,G,R
            using var B = ch[0];
            using var G = ch[1];
            using var R = ch[2];

            using var picR = new Mat(); Cv2.Threshold(R, picR, thrR, 255, ThresholdTypes.Binary);
            using var picG = new Mat(); Cv2.Threshold(G, picG, thrG, 255, ThresholdTypes.Binary);
            using var picB = new Mat(); Cv2.Threshold(B, picB, thrB, 255, ThresholdTypes.Binary);

            using var tmpAnd = new Mat();
            using var picBin = new Mat();
            Cv2.BitwiseAnd(picR, picG, tmpAnd);
            Cv2.BitwiseAnd(tmpAnd, picB, picBin);

            var (a1, b1, n1) = RegresLinImageGlobal(picBin, border1, regresThrPx);
            if (n1 < 2 || double.IsNaN(a1) || double.IsNaN(b1))
                return new Result(false, double.NaN, 0.0, "a1: too few points", double.NaN, double.NaN, null, null, null);

            int maximumPosition = FindMaximumPosition(picB, border1, border2Width);

            // MATLAB correction: maxPos = round(maxPos * scale) + extra
            maximumPosition = (int)Math.Round((double)maximumPosition * maxPosScale) + maxPosExtra;
            maximumPosition = Math.Clamp(maximumPosition, border1.Y, border1.Y + border1.Height - 1);

            AddReflection(picBin, picB, maximumPosition, border1, border2Width);

            var border2 = new Rect(
                border1.X,
                maximumPosition,
                Math.Min(border2Width, dimX - border1.X),
                Math.Max(1, (border1.Y + border1.Height) - maximumPosition)
            );
            border2 = ClipRect(border2, dimX, dimY);

            var (a2, b2, n2) = RegresLinImageGlobal(picB, border2, regresThrPx);
            if (n2 < 2 || double.IsNaN(a2) || double.IsInfinity(a2) || Math.Abs(a2) < 1e-12)
                return new Result(false, double.NaN, 0.0, "a2: too few points / NaN", double.NaN, double.NaN, null, null, null);

            if (!TryIntersection(a1, b1, a2, b2, out double xI, out double yI))
                return new Result(false, double.NaN, 0.0, "Intersection not found", double.NaN, double.NaN, null, null, null);

            int cx = (int)Math.Round(xI);
            int cy = (int)Math.Round(yI);

            int xStart = tmpUseAbs ? Math.Abs(cx - tmpOffsetX) : (cx - tmpOffsetX);
            int yStart = tmpUseAbs ? Math.Abs(cy - tmpOffsetY) : (cy - tmpOffsetY);

            var tmpRect = ClipRect(new Rect(xStart, yStart, tmpW, tmpH), dimX, dimY);
            if (tmpRect.Width < 5 || tmpRect.Height < 5)
                return new Result(false, double.NaN, 0.0, "tmpRect too small", xI, yI, null, null, null);

            // Ridge yLine[x] from picBin in tmpRect
            using var picBinTmp = new Mat(picBin, tmpRect);
            var yLine = new float[tmpRect.Width];
            for (int i = 0; i < yLine.Length; i++) yLine[i] = float.NaN;

            for (int x = 0; x < tmpRect.Width; x++)
            {
                double sumY = 0;
                int cnt = 0;
                for (int y = 0; y < tmpRect.Height; y++)
                {
                    if (picBinTmp.At<byte>(y, x) == 255)
                    {
                        sumY += y;
                        cnt++;
                    }
                }
                if (cnt > 0)
                    yLine[x] = (float)(sumY / cnt);
            }

            int W = yLine.Length;
            var dRaw = new double[W];
            var valid = new bool[W];

            for (int i = 0; i < W; i++)
            {
                if (!float.IsNaN(yLine[i]) && !float.IsInfinity(yLine[i]))
                {
                    int xg = tmpRect.X + i;
                    double yg = tmpRect.Y + (double)yLine[i];
                    double pred = a1 * xg + b1;
                    dRaw[i] = yg - pred;
                    valid[i] = true;
                }
                else
                {
                    dRaw[i] = double.NaN;
                    valid[i] = false;
                }
            }

            FillNaNsLinearInPlace(dRaw);
            var dSmooth = SavGol7Poly2(dRaw);

            int xInterCrop = (int)Math.Round(xI) - tmpRect.X;
            int startIdx = xInterCrop + settleOffset;

            int? iSettle = FirstSettlementIndex(dSmooth, valid, startIdx, settleLen, settleThrPx);

            double gapPx;
            int? xRealGlobal = null;
            PointD? filteredPoint = null;

            if (iSettle.HasValue)
            {
                xRealGlobal = tmpRect.X + iSettle.Value;
                gapPx = (double)xRealGlobal.Value - xI;

                double y;
                if (iSettle.Value >= 0 && iSettle.Value < yLine.Length && !float.IsNaN(yLine[iSettle.Value]))
                    y = tmpRect.Y + (double)yLine[iSettle.Value];
                else
                    y = a1 * xRealGlobal.Value + b1;

                filteredPoint = new PointD(xRealGlobal.Value, y);
            }
            else
            {
                gapPx = double.NaN;
            }

            double quality = iSettle.HasValue ? 1.0 : 0.0;

            // Matlab variant placeholder marker (curvature max)
            int? iCurv = CurvatureContactIndex(yLine, valid, xInterCrop);
            PointD? matlabPoint = null;
            double matlabGap = double.NaN;
            double matlabQ = 0.0;
            if (iCurv.HasValue)
            {
                int xg = tmpRect.X + iCurv.Value;
                double yg = (!float.IsNaN(yLine[iCurv.Value])) ? (tmpRect.Y + yLine[iCurv.Value]) : (a1 * xg + b1);
                matlabPoint = new PointD(xg, yg);
                matlabGap = xg - xI;
                matlabQ = 1.0;
            }

            string diagText =
                $"thr=({thrR},{thrG},{thrB}) " +
                $"roi=({border1.X},{border1.Y},{border1.Width},{border1.Height}) " +
                $"maxPos={maximumPosition} w2={border2Width} scale={maxPosScale:0.###} off={maxPosExtra} " +
                $"n1={n1} n2={n2} I=({xI:0},{yI:0}) tmp=({tmpRect.X},{tmpRect.Y},{tmpRect.Width},{tmpRect.Height}) " +
                $"matlab={(iCurv.HasValue ? iCurv.Value.ToString() : "NA")} " +
                $"settle={(iSettle.HasValue ? iSettle.Value.ToString() : "NA")} gapPx={(double.IsNaN(gapPx) ? "NA" : gapPx.ToString("0.##"))}";

            var dd = new DetectionDiagnostics(
                Side: side,
                Border1: new RoiRect(border1.X, border1.Y, border1.Width, border1.Height),
                Border2: new RoiRect(border2.X, border2.Y, border2.Width, border2.Height),
                TmpRect: new RoiRect(tmpRect.X, tmpRect.Y, tmpRect.Width, tmpRect.Height),
                MaximumPositionY: maximumPosition,
                Line1: new LineAb(a1, b1, n1),
                Line2: new LineAb(a2, b2, n2),
                IntersectionGlobal: new PointD(xI, yI),
                Matlab: new AlgoDiagnostics(
                    Ok: matlabPoint is not null,
                    GapPx: matlabGap,
                    Quality: matlabQ,
                    ContactPointGlobal: matlabPoint,
                    ResultPointGlobal: matlabPoint,
                    ResultIndexCrop: iCurv,
                    Note: "Curvature(contact) placeholder"
                ),
                Filtered: new AlgoDiagnostics(
                    Ok: iSettle.HasValue,
                    GapPx: gapPx,
                    Quality: quality,
                    ContactPointGlobal: filteredPoint,
                    ResultPointGlobal: filteredPoint,
                    ResultIndexCrop: iSettle,
                    Note: "SavGol+settlement"
                ),
                DiagnosticText: diagText
            );

            return new Result(true, gapPx, quality, diagText, xI, yI, iSettle, xRealGlobal, dd);
        }
        catch (Exception ex)
        {
            return new Result(false, double.NaN, 0.0, "Exception: " + ex.Message, double.NaN, double.NaN, null, null, null);
        }
    }

    private static (double a, double b, int n) RegresLinImageGlobal(Mat binFull, Rect r, double thrPx)
    {
        r = ClipRect(r, binFull.Cols, binFull.Rows);
        using var roi = new Mat(binFull, r);

        int W = roi.Cols;
        int H = roi.Rows;

        double[] yLine = new double[W];

        for (int x = 0; x < W; x++)
        {
            double sumY = 0;
            int cnt = 0;
            for (int y = 0; y < H; y++)
            {
                if (roi.At<byte>(y, x) == 255)
                {
                    sumY += y;
                    cnt++;
                }
            }
            if (cnt > 0) yLine[x] = sumY / cnt;
        }

        var (a1, b1, n1) = FitFromYLine(yLine);
        if (n1 < 2) return (double.NaN, double.NaN, n1);

        for (int x = 0; x < W; x++)
        {
            if (yLine[x] > 0)
            {
                double pred = a1 * x + b1;
                if (Math.Abs(yLine[x] - pred) > thrPx)
                    yLine[x] = 0;
            }
        }

        var (a2, b2, n2) = FitFromYLine(yLine);
        if (n2 < 2) return (double.NaN, double.NaN, n2);

        double a = a2;
        double b = b2 + r.Y - a * r.X;
        return (a, b, n2);

        static (double a, double b, int n) FitFromYLine(double[] yLineLocal)
        {
            double sumX2 = 0, sumX = 0, sumY = 0, sumXY = 0;
            int n = 0;
            for (int x = 0; x < yLineLocal.Length; x++)
            {
                double y = yLineLocal[x];
                if (y > 0)
                {
                    sumX2 += x * x;
                    sumX += x;
                    sumXY += x * y;
                    sumY += y;
                    n++;
                }
            }
            if (n < 2) return (double.NaN, double.NaN, n);

            double denom = (n * sumX2 - sumX * sumX);
            if (Math.Abs(denom) < 1e-12) return (double.NaN, double.NaN, n);

            double a = (n * sumXY - sumX * sumY) / denom;
            double b = (sumX2 * sumY - sumX * sumXY) / denom;
            return (a, b, n);
        }
    }

    private static int FindMaximumPosition(Mat picBbin, Rect border, int widthPx)
    {
        border = ClipRect(border, picBbin.Cols, picBbin.Rows);

        int xmin = border.X;
        int ymin = border.Y;
        int ymax = border.Y + border.Height - 1;
        int x2 = Math.Min(xmin + widthPx, picBbin.Cols - 1);

        int H = ymax - ymin + 1;
        int[] histY = new int[H];

        for (int i = 0; i < H; i++)
        {
            int y = ymin + i;
            int cnt = 0;
            for (int x = xmin; x <= x2; x++)
                if (picBbin.At<byte>(y, x) == 255) cnt++;
            histY[i] = cnt;
        }

        int bestI = 0;
        int bestVal = -1;
        for (int i = 0; i < H - 1; i++)
        {
            int d = Math.Abs(histY[i + 1] - histY[i]);
            if (d > bestVal)
            {
                bestVal = d;
                bestI = i;
            }
        }

        return ymin + bestI;
    }

    private static void AddReflection(Mat picBin, Mat picBbin, int maxPos, Rect border, int widthPx)
    {
        int xmin = border.X;
        int ymin = maxPos;
        int ymax = border.Y + border.Height - 1;
        int x2 = Math.Min(xmin + widthPx, picBin.Cols - 1);

        ymax = Math.Min(ymax, picBin.Rows - 1);
        ymin = Math.Clamp(ymin, 0, picBin.Rows - 1);

        for (int y = ymin; y <= ymax; y++)
            for (int x = xmin; x <= x2; x++)
                picBin.Set<byte>(y, x, picBbin.At<byte>(y, x));
    }

    private static bool TryIntersection(double a1, double b1, double a2, double b2, out double x, out double y)
    {
        x = double.NaN;
        y = double.NaN;
        double denom = (a1 - a2);
        if (Math.Abs(denom) < 1e-12) return false;
        x = (b2 - b1) / denom;
        y = a1 * x + b1;
        return true;
    }

    private static Rect ClipRect(Rect r, int W, int H)
    {
        int x = Math.Clamp(r.X, 0, W - 1);
        int y = Math.Clamp(r.Y, 0, H - 1);
        int w = Math.Clamp(r.Width, 1, W - x);
        int h = Math.Clamp(r.Height, 1, H - y);
        return new Rect(x, y, w, h);
    }

    private static double[] SavGol7Poly2(double[] x)
    {
        int n = x.Length;
        var y = new double[n];
        if (n == 0) return y;

        for (int i = 0; i < n; i++) y[i] = x[i];
        if (n < SG_WIN) return y;

        for (int i = SG_HALF; i <= n - 1 - SG_HALF; i++)
        {
            double v =
                (-2.0) * x[i - 3] +
                (3.0) * x[i - 2] +
                (6.0) * x[i - 1] +
                (7.0) * x[i] +
                (6.0) * x[i + 1] +
                (3.0) * x[i + 2] +
                (-2.0) * x[i + 3];

            y[i] = v / 21.0;
        }
        return y;
    }

    private static void FillNaNsLinearInPlace(double[] a)
    {
        int n = a.Length;
        int i = 0;

        while (i < n && double.IsNaN(a[i])) i++;
        if (i == n) return;

        for (int j = 0; j < i; j++) a[j] = a[i];

        while (i < n)
        {
            int i0 = i;
            while (i < n && !double.IsNaN(a[i])) i++;
            int i1 = i;

            if (i1 >= n) break;

            int j = i1;
            while (j < n && double.IsNaN(a[j])) j++;
            if (j >= n)
            {
                for (int k = i1; k < n; k++) a[k] = a[i0];
                break;
            }

            double left = a[i0];
            double right = a[j];
            int gap = j - i0;

            for (int k = i0 + 1; k < j; k++)
            {
                double t = (double)(k - i0) / (double)gap;
                a[k] = left + (right - left) * t;
            }

            i = j;
        }
    }

    private static int? FirstSettlementIndex(double[] dSmooth, bool[] valid, int startIdx, int thrLen, double thrPx)
    {
        int n = dSmooth.Length;
        int last = n - thrLen;
        if (last < 0) return null;

        startIdx = Math.Clamp(startIdx, 0, last);

        for (int i = startIdx; i <= last; i++)
        {
            bool ok = true;
            for (int k = 0; k < thrLen; k++)
            {
                int j = i + k;
                if (!valid[j]) { ok = false; break; }
                if (Math.Abs(dSmooth[j]) >= thrPx) { ok = false; break; }
            }
            if (ok) return i;
        }
        return null;
    }

    private static int? CurvatureContactIndex(float[] yLine, bool[] valid, int xInterCrop)
    {
        if (yLine is null || yLine.Length < 5) return null;

        int n = yLine.Length;
        int from = Math.Clamp(xInterCrop - 10, 2, n - 3);
        int to = Math.Clamp(xInterCrop + 80, 2, n - 3);
        if (to <= from) return null;

        double best = double.NegativeInfinity;
        int bestI = -1;

        for (int i = from; i <= to; i++)
        {
            if (!valid[i - 1] || !valid[i] || !valid[i + 1]) continue;
            if (float.IsNaN(yLine[i - 1]) || float.IsNaN(yLine[i]) || float.IsNaN(yLine[i + 1])) continue;

            double ym1 = yLine[i - 1];
            double y0 = yLine[i];
            double yp1 = yLine[i + 1];

            double dy = (yp1 - ym1) * 0.5;
            double d2y = yp1 - 2.0 * y0 + ym1;
            double denom = Math.Pow(1.0 + dy * dy, 1.5);
            if (denom < 1e-9) denom = 1e-9;

            double kappa = Math.Abs(d2y) / denom;
            if (kappa > best)
            {
                best = kappa;
                bestI = i;
            }
        }

        return bestI >= 0 ? bestI : null;
    }
}
