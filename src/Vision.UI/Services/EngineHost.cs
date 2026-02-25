using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vision.Core;
using Vision.Service.Composition;
using Vision.Service.State;

namespace Vision.UI.Services;

public static class EngineHost
{
    private static IHost? _host;

    public static AppState State { get; private set; } = null!;

    public static async Task StartAsync(string? userAppsettingsPath = null, CancellationToken ct = default)
    {
        if (_host is not null) return;

        _host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(cfg =>
            {
                cfg.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);

                if (!string.IsNullOrWhiteSpace(userAppsettingsPath))
                    cfg.AddJsonFile(userAppsettingsPath, optional: true, reloadOnChange: true);

                cfg.AddEnvironmentVariables(prefix: "VISION_");
            })
            .ConfigureServices((ctx, services) =>
            {
                var plcIp = ctx.Configuration["Plc:Ip"] ?? "192.168.0.10";
                var camSource = ctx.Configuration["Cameras:Source"] ?? "C:\\data\\frames";

                var dbNumber = TryInt(ctx.Configuration["Plc:DbNumber"], 1121);
                var rack = TryShort(ctx.Configuration["Plc:Rack"], 0);
                var slot = TryShort(ctx.Configuration["Plc:Slot"], 2);

                var timings = ReadTimings(ctx.Configuration);

                var left = ReadVisionSide(ctx.Configuration, "Vision:Left");
                var right = ReadVisionSide(ctx.Configuration, "Vision:Right");

                services.AddVisionEngine(
                    plcIp,
                    camSource,
                    plcDbNumber: dbNumber,
                    plcRack: rack,
                    plcSlot: slot,
                    plcTimings: timings,
                    visionLeft: left,
                    visionRight: right);
            })
            .ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddConsole();
            })
            .Build();

        State = _host.Services.GetRequiredService<AppState>();
        await _host.StartAsync(ct);
    }

    private static PlcHandshakeTimings ReadTimings(IConfiguration cfg)
        => new()
        {
            ResetPulseMs = TryInt(cfg["Plc:Timings:ResetPulseMs"], 120),
            PollMs = TryInt(cfg["Plc:Timings:PollMs"], 20),
            WaitPlcReadyMs = TryInt(cfg["Plc:Timings:WaitPlcReadyMs"], 5000),
            WaitAckMs = TryInt(cfg["Plc:Timings:WaitAckMs"], 800),
            WaitDoneMs = TryInt(cfg["Plc:Timings:WaitDoneMs"], 2500),
            PcWatchdogMs = TryInt(cfg["Plc:Timings:PcWatchdogMs"], 4000),
            WatchdogSafetyMarginMs = TryInt(cfg["Plc:Timings:WatchdogSafetyMarginMs"], 1000),
            PulseResetAtStart = TryBool(cfg["Plc:Timings:PulseResetAtStart"], true),
            SendResetAfterFinish = TryBool(cfg["Plc:Timings:SendResetAfterFinish"], true),
            ModeAutoAllowed = TryBool(cfg["Plc:Timings:ModeAutoAllowed"], false),
        };

    private static VisionSideSettings ReadVisionSide(IConfiguration cfg, string key)
    {
        var s = new VisionSideSettings();

        s.Thresholds.R = TryInt(cfg[$"{key}:Thresholds:R"], s.Thresholds.R);
        s.Thresholds.G = TryInt(cfg[$"{key}:Thresholds:G"], s.Thresholds.G);
        s.Thresholds.B = TryInt(cfg[$"{key}:Thresholds:B"], s.Thresholds.B);

        s.RoiBorder1.X = TryInt(cfg[$"{key}:RoiBorder1:X"], s.RoiBorder1.X);
        s.RoiBorder1.Y = TryInt(cfg[$"{key}:RoiBorder1:Y"], s.RoiBorder1.Y);
        s.RoiBorder1.W = TryInt(cfg[$"{key}:RoiBorder1:W"], s.RoiBorder1.W);
        s.RoiBorder1.H = TryInt(cfg[$"{key}:RoiBorder1:H"], s.RoiBorder1.H);

        s.MaxPos.SearchWidthPx = TryInt(cfg[$"{key}:MaxPos:SearchWidthPx"], s.MaxPos.SearchWidthPx);
        s.MaxPos.Scale = TryDouble(cfg[$"{key}:MaxPos:Scale"], s.MaxPos.Scale);
        s.MaxPos.ExtraOffsetPx = TryInt(cfg[$"{key}:MaxPos:ExtraOffsetPx"], s.MaxPos.ExtraOffsetPx);

        s.TmpRect.OffsetX = TryInt(cfg[$"{key}:TmpRect:OffsetX"], s.TmpRect.OffsetX);
        s.TmpRect.OffsetY = TryInt(cfg[$"{key}:TmpRect:OffsetY"], s.TmpRect.OffsetY);
        s.TmpRect.Width = TryInt(cfg[$"{key}:TmpRect:Width"], s.TmpRect.Width);
        s.TmpRect.Height = TryInt(cfg[$"{key}:TmpRect:Height"], s.TmpRect.Height);
        s.TmpRect.UseAbsStart = TryBool(cfg[$"{key}:TmpRect:UseAbsStart"], s.TmpRect.UseAbsStart);

        s.Regression.ResidualThrPx = TryDouble(cfg[$"{key}:Regression:ResidualThrPx"], s.Regression.ResidualThrPx);

        s.Settlement.ThrPx = TryDouble(cfg[$"{key}:Settlement:ThrPx"], s.Settlement.ThrPx);
        s.Settlement.Len = TryInt(cfg[$"{key}:Settlement:Len"], s.Settlement.Len);
        s.Settlement.Offset = TryInt(cfg[$"{key}:Settlement:Offset"], s.Settlement.Offset);

        return s;
    }

    private static int TryInt(string? s, int fallback)
        => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private static short TryShort(string? s, short fallback)
        => short.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private static bool TryBool(string? s, bool fallback)
        => bool.TryParse(s, out var v) ? v : fallback;

    private static double TryDouble(string? s, double fallback)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public static async Task StopAsync(CancellationToken ct = default)
    {
        if (_host is null) return;
        await _host.StopAsync(ct);
        _host.Dispose();
        _host = null;
    }
}
