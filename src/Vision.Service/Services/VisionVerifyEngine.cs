using System;
using OpenCvSharp;
using Vision.Core;

namespace Vision.Service.Services;

/// <summary>
/// Verification helper that produces 4 debug panels (PNG) + real gap compute.
/// Input: encoded image bytes (JPG/PNG) -> Mat.FromImageData.
/// Output: VerifyOutput with PNG panels + diagnostics.
/// </summary>
public static class VisionVerifyEngine
{
    private const int AUTO_MARGIN_LEFT = 250;
    private const int AUTO_MARGIN_RIGHT = 900;
    private const int AUTO_MARGIN_TOP = 350;
    private const int AUTO_MARGIN_BOTTOM = 350;

    private static readonly Scalar HSV_LO = new(85, 60, 30);
    private static readonly Scalar HSV_HI = new(150, 255, 255);

    public sealed record VerifyOutput(
        bool Ok,
        double GapPx,
        double Quality,
        string Diagnostic,
        int ThrR,
        int ThrG,
        int ThrB,
        int RoiX,
        int RoiY,
        int RoiW,
        int RoiH,
        byte[] PngOriginalOverlay,
        byte[] PngMatlabLike,
        byte[] PngBinaryMask,
        byte[] PngFiltered,
        DetectionDiagnostics? Diagnostics
    );

    public static VerifyOutput Run(
        byte[] encodedImage,
        SideId side,
        VisionSideSettings settings,
        bool autoRoi)
    {
        settings ??= new VisionSideSettings();

        if (encodedImage is null || encodedImage.Length == 0)
            return Fail("Empty image bytes", settings);

        using var src = Mat.FromImageData(encodedImage, ImreadModes.Color);
        if (src.Empty())
            return Fail("Decode failed (Mat.Empty)", settings);

        int W = src.Cols;
        int H = src.Rows;

        int thrR = Math.Clamp(settings.Thresholds?.R ?? 0, 0, 255);
        int thrG = Math.Clamp(settings.Thresholds?.G ?? 0, 0, 255);
        int thrB = Math.Clamp(settings.Thresholds?.B ?? 0, 0, 255);

        var roi = settings.RoiBorder1 ?? new RoiRect(200, 400, 1100, 450);
        int roiX = roi.X;
        int roiY = roi.Y;
        int roiW = roi.W;
        int roiH = roi.H;

        if (autoRoi)
        {
            var auto = AutoDetectRoi(src);
            roiX = auto.X;
            roiY = auto.Y;
            roiW = auto.Width;
            roiH = auto.Height;
        }

        var border1 = ClipRect(new Rect(roiX, roiY, roiW, roiH), W, H);

        // Clone settings for compute (to avoid modifying live UI object during this run)
        var compute = CloneSettings(settings);
        compute.Thresholds.R = thrR;
        compute.Thresholds.G = thrG;
        compute.Thresholds.B = thrB;
        compute.RoiBorder1.X = border1.X;
        compute.RoiBorder1.Y = border1.Y;
        compute.RoiBorder1.W = border1.Width;
        compute.RoiBorder1.H = border1.Height;

        // Binary mask for visualization
        Cv2.Split(src, out Mat[] ch); // B,G,R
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

        var algo = new KernLaserGapAlgorithm();
        var res = algo.ComputeGapPx(src, compute, side);

        var diag = res.Diagnostics;

        // Panels
        using var panelOriginal = src.Clone();
        DrawOriginalOverlay(panelOriginal, diag, res);

        using var panelMask = new Mat();
        Cv2.CvtColor(picBin, panelMask, ColorConversionCodes.GRAY2BGR);
        DrawMaskOverlay(panelMask, diag);

        using var panelMatlab = RenderAlgoCropPanel(src, diag, diag?.Matlab, title: "Detekce Matlab");
        using var panelFiltered = RenderAlgoCropPanel(src, diag, diag?.Filtered, title: "Detekce s filtrem");

        return new VerifyOutput(
            Ok: res.Ok,
            GapPx: res.GapPx,
            Quality: res.Quality,
            Diagnostic: res.Diagnostic,
            ThrR: thrR,
            ThrG: thrG,
            ThrB: thrB,
            RoiX: border1.X,
            RoiY: border1.Y,
            RoiW: border1.Width,
            RoiH: border1.Height,
            PngOriginalOverlay: EncodePng(panelOriginal),
            PngMatlabLike: EncodePng(panelMatlab),
            PngBinaryMask: EncodePng(panelMask),
            PngFiltered: EncodePng(panelFiltered),
            Diagnostics: diag
        );
    }

    private static VisionSideSettings CloneSettings(VisionSideSettings s)
    {
        return new VisionSideSettings
        {
            Thresholds = new ThresholdSettings { R = s.Thresholds.R, G = s.Thresholds.G, B = s.Thresholds.B },
            RoiBorder1 = new RoiRect(s.RoiBorder1.X, s.RoiBorder1.Y, s.RoiBorder1.W, s.RoiBorder1.H),
            MaxPos = new MaxPosSettings { SearchWidthPx = s.MaxPos.SearchWidthPx, Scale = s.MaxPos.Scale, ExtraOffsetPx = s.MaxPos.ExtraOffsetPx },
            TmpRect = new TmpRectSettings { OffsetX = s.TmpRect.OffsetX, OffsetY = s.TmpRect.OffsetY, Width = s.TmpRect.Width, Height = s.TmpRect.Height, UseAbsStart = s.TmpRect.UseAbsStart },
            Regression = new RegressionSettings { ResidualThrPx = s.Regression.ResidualThrPx },
            Settlement = new SettlementSettings { ThrPx = s.Settlement.ThrPx, Len = s.Settlement.Len, Offset = s.Settlement.Offset },
        };
    }

    private static void DrawOriginalOverlay(Mat img, DetectionDiagnostics? d, KernLaserGapAlgorithm.Result r)
    {
        Cv2.PutText(img, "ORIGINAL + DETEKCE", new Point(10, 25), HersheyFonts.HersheySimplex, 0.8, new Scalar(0, 255, 0), 2);

        if (d is null)
            return;

        Cv2.Rectangle(img, new Rect(d.Border1.X, d.Border1.Y, d.Border1.W, d.Border1.H), new Scalar(0, 255, 255), 2);
        Cv2.Rectangle(img, new Rect(d.TmpRect.X, d.TmpRect.Y, d.TmpRect.W, d.TmpRect.H), new Scalar(255, 255, 0), 2);

        // lines
        if (!double.IsNaN(d.Line1.A) && !double.IsNaN(d.Line1.B))
            DrawLine(img, d.Line1.A, d.Line1.B, new Scalar(0, 255, 0), 2);

        if (!double.IsNaN(d.Line2.A) && !double.IsNaN(d.Line2.B))
            DrawLine(img, d.Line2.A, d.Line2.B, new Scalar(0, 165, 255), 2);

        // intersection
        if (!double.IsNaN(d.IntersectionGlobal.X) && !double.IsNaN(d.IntersectionGlobal.Y))
        {
            var p = new Point((int)Math.Round(d.IntersectionGlobal.X), (int)Math.Round(d.IntersectionGlobal.Y));
            Cv2.DrawMarker(img, p, new Scalar(255, 0, 255), MarkerTypes.Cross, 24, 2);
        }

        // matlab point
        if (d.Matlab.ContactPointGlobal is { } pm)
        {
            var p = new Point((int)Math.Round(pm.X), (int)Math.Round(pm.Y));
            Cv2.DrawMarker(img, p, new Scalar(0, 165, 255), MarkerTypes.TiltedCross, 18, 2);
        }

        // filtered point
        if (d.Filtered.ContactPointGlobal is { } pf)
        {
            var p = new Point((int)Math.Round(pf.X), (int)Math.Round(pf.Y));
            Cv2.DrawMarker(img, p, new Scalar(255, 255, 255), MarkerTypes.Cross, 18, 2);
        }

        string t = r.Ok
            ? $"gapPx={(double.IsNaN(r.GapPx) ? "NA" : r.GapPx.ToString("0.##"))}  Q={r.Quality:0.00}"
            : "FAILED";
        Cv2.PutText(img, t, new Point(10, img.Rows - 15), HersheyFonts.HersheySimplex, 0.8, new Scalar(0, 255, 0), 2);
    }

    private static void DrawMaskOverlay(Mat imgBgr, DetectionDiagnostics? d)
    {
        Cv2.PutText(imgBgr, "BINARNI MASKA (AND RGB)", new Point(10, 25), HersheyFonts.HersheySimplex, 0.75, new Scalar(255, 255, 0), 2);
        if (d is null) return;

        Cv2.Rectangle(imgBgr, new Rect(d.Border1.X, d.Border1.Y, d.Border1.W, d.Border1.H), new Scalar(0, 255, 255), 2);
        Cv2.Rectangle(imgBgr, new Rect(d.TmpRect.X, d.TmpRect.Y, d.TmpRect.W, d.TmpRect.H), new Scalar(255, 255, 0), 2);
    }

    /// <summary>
    /// Renders a "Matlab" or "Filtered" crop panel.
    ///
    /// IMPORTANT:
    /// tmpRect can be very small (e.g. 130x100). In UI we show panels in a Viewbox,
    /// which scales the bitmap up -> text/lines look huge and thick.
    ///
    /// Fix: upscale the crop internally to a reasonable size BEFORE drawing overlays.
    /// Then UI scaling is ~1x and drawings look normal.
    /// </summary>
    private static Mat RenderAlgoCropPanel(Mat src, DetectionDiagnostics? d, AlgoDiagnostics? algo, string title)
    {
        Rect cropRect;
        if (d is not null)
            cropRect = ClipRect(new Rect(d.TmpRect.X, d.TmpRect.Y, d.TmpRect.W, d.TmpRect.H), src.Cols, src.Rows);
        else
            cropRect = ClipRect(new Rect(0, 0, Math.Min(320, src.Cols), Math.Min(240, src.Rows)), src.Cols, src.Rows);

        if (cropRect.Width < 5 || cropRect.Height < 5)
            cropRect = ClipRect(new Rect(0, 0, Math.Min(320, src.Cols), Math.Min(240, src.Rows)), src.Cols, src.Rows);

        // base crop
        Mat crop = new Mat(src, cropRect).Clone();

        // upscale small crops to avoid huge-looking drawings after Viewbox scaling
        double s = 1.0;
        const double TARGET_W = 520.0;
        const double TARGET_H = 400.0;
        double sCandidate = Math.Min(TARGET_W / cropRect.Width, TARGET_H / cropRect.Height);
        if (sCandidate > 1.0)
            s = Math.Min(6.0, sCandidate); // cap

        if (s > 1.01)
        {
            var resized = new Mat();
            Cv2.Resize(crop, resized,
                new Size((int)Math.Round(cropRect.Width * s), (int)Math.Round(cropRect.Height * s)),
                0, 0, InterpolationFlags.Linear);
            crop.Dispose();
            crop = resized;
        }

        // draw text smaller (now crop is larger)
        Cv2.PutText(crop, title, new Point(10, 28), HersheyFonts.HersheySimplex, 0.8, new Scalar(0, 255, 0), 2);

        if (d is not null)
        {
            // draw local lines (scaled)
            if (!double.IsNaN(d.Line1.A) && !double.IsNaN(d.Line1.B))
            {
                double bLocal = d.Line1.A * cropRect.X + d.Line1.B - cropRect.Y;
                DrawLine(crop, d.Line1.A, bLocal * s, new Scalar(0, 255, 0), 2);
            }
            if (!double.IsNaN(d.Line2.A) && !double.IsNaN(d.Line2.B))
            {
                double bLocal = d.Line2.A * cropRect.X + d.Line2.B - cropRect.Y;
                DrawLine(crop, d.Line2.A, bLocal * s, new Scalar(0, 165, 255), 2);
            }

            // intersection local (scaled)
            if (!double.IsNaN(d.IntersectionGlobal.X) && !double.IsNaN(d.IntersectionGlobal.Y))
            {
                var p = new Point(
                    (int)Math.Round((d.IntersectionGlobal.X - cropRect.X) * s),
                    (int)Math.Round((d.IntersectionGlobal.Y - cropRect.Y) * s)
                );
                Cv2.DrawMarker(crop, p, new Scalar(255, 0, 255), MarkerTypes.Cross, 30, 2);
            }
        }

        // algorithm-specific point (scaled)
        if (algo?.ContactPointGlobal is { } p0)
        {
            var p = new Point(
                (int)Math.Round((p0.X - cropRect.X) * s),
                (int)Math.Round((p0.Y - cropRect.Y) * s)
            );
            Cv2.DrawMarker(crop, p, new Scalar(255, 255, 255), MarkerTypes.TiltedCross, 28, 2);
        }

        if (algo is not null)
        {
            string info = algo.Ok
                ? $"gapPx={(double.IsNaN(algo.GapPx) ? "NA" : algo.GapPx.ToString("0.##"))}  Q={algo.Quality:0.00}"
                : "n/a";
            Cv2.PutText(crop, info, new Point(10, crop.Rows - 18), HersheyFonts.HersheySimplex, 0.8, new Scalar(0, 255, 0), 2);
        }

        return crop;
    }

    private static void DrawLine(Mat img, double a, double b, Scalar color, int thickness)
    {
        int x0 = 0;
        int x1 = img.Cols - 1;
        int y0 = (int)Math.Round(a * x0 + b);
        int y1 = (int)Math.Round(a * x1 + b);
        Cv2.Line(img, new Point(x0, y0), new Point(x1, y1), color, thickness);
    }

    private static Rect AutoDetectRoi(Mat src)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(src, hsv, ColorConversionCodes.BGR2HSV);

        using var mask = new Mat();
        Cv2.InRange(hsv, HSV_LO, HSV_HI, mask);

        using var k = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(7, 7));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Close, k, iterations: 2);

        Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        if (contours.Length == 0)
            return ClipRect(new Rect(200, 400, 1100, 450), src.Cols, src.Rows);

        int best = 0;
        double bestA = 0;
        for (int i = 0; i < contours.Length; i++)
        {
            double a = Cv2.ContourArea(contours[i]);
            if (a > bestA) { bestA = a; best = i; }
        }

        var bb = Cv2.BoundingRect(contours[best]);

        int x = bb.X - AUTO_MARGIN_LEFT;
        int y = bb.Y - AUTO_MARGIN_TOP;
        int w = bb.Width + AUTO_MARGIN_LEFT + AUTO_MARGIN_RIGHT;
        int h = bb.Height + AUTO_MARGIN_TOP + AUTO_MARGIN_BOTTOM;

        return ClipRect(new Rect(x, y, w, h), src.Cols, src.Rows);
    }

    private static byte[] EncodePng(Mat img)
    {
        Cv2.ImEncode(".png", img, out var buf);
        return buf.ToArray();
    }

    private static Rect ClipRect(Rect r, int W, int H)
    {
        int x = Math.Clamp(r.X, 0, W - 1);
        int y = Math.Clamp(r.Y, 0, H - 1);
        int w = Math.Clamp(r.Width, 1, W - x);
        int h = Math.Clamp(r.Height, 1, H - y);
        return new Rect(x, y, w, h);
    }

    private static VerifyOutput Fail(string msg, VisionSideSettings s)
    {
        int thrR = Math.Clamp(s.Thresholds?.R ?? 0, 0, 255);
        int thrG = Math.Clamp(s.Thresholds?.G ?? 0, 0, 255);
        int thrB = Math.Clamp(s.Thresholds?.B ?? 0, 0, 255);

        var roi = s.RoiBorder1 ?? new RoiRect(200, 400, 1100, 450);

        return new VerifyOutput(
            Ok: false,
            GapPx: double.NaN,
            Quality: 0,
            Diagnostic: msg,
            ThrR: thrR,
            ThrG: thrG,
            ThrB: thrB,
            RoiX: roi.X,
            RoiY: roi.Y,
            RoiW: roi.W,
            RoiH: roi.H,
            PngOriginalOverlay: Array.Empty<byte>(),
            PngMatlabLike: Array.Empty<byte>(),
            PngBinaryMask: Array.Empty<byte>(),
            PngFiltered: Array.Empty<byte>(),
            Diagnostics: null
        );
    }
}
