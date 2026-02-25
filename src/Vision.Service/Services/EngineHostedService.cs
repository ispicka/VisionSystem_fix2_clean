using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vision.Core;
using Vision.Service.Composition;
using Vision.Service.State;

namespace Vision.Service.Services;

public class EngineHostedService : IHostedService
{
    private readonly AppState _state;
    private readonly ILogger<EngineHostedService> _logger;

    public EngineHostedService(AppState state, ILogger<EngineHostedService> logger)
    {
        _state = state;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Vision Engine started");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Vision Engine stopped");
        return Task.CompletedTask;
    }
}

//namespace Vision.UI.Services;

/// <summary>
/// Starts the same backend engine (Orchestrator) inside the UI process.
/// Later you can split to separate service if needed.
/// </summary>
public static class EngineHost
{
    private static IHost? _host;

    public static AppState State { get; private set; } = null!;

    /// <param name="userAppsettingsPath">
    /// Optional per-user JSON settings file (overrides appsettings.json defaults).
    /// Typical path: %APPDATA%\KERN\VisionSystem\appsettings.user.json
    /// </param>
    public static async Task StartAsync(string? userAppsettingsPath = null, CancellationToken ct = default)
    {
        if (_host is not null) return;

        _host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(cfg =>
            {
                // 1) repo/app defaults (optional)
                cfg.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);

                // 2) user override (optional)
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

                // Vision per-side settings (from config). We avoid IConfigurationBinder dependency here.
                var visionLeft = ReadVisionSide(ctx.Configuration, sideKey: "Vision:Left");
                var visionRight = ReadVisionSide(ctx.Configuration, sideKey: "Vision:Right");

                services.AddVisionEngine(
                    plcIp,
                    camSource,
                    plcDbNumber: dbNumber,
                    plcRack: rack,
                    plcSlot: slot,
                    plcTimings: timings,
                    visionLeft: visionLeft,
                    visionRight: visionRight);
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
    {
        return new PlcHandshakeTimings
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
    }

    private static VisionSideSettings ReadVisionSide(IConfiguration cfg, string sideKey)
    {
        // Defaults come from constructors in VisionSideSettings.
        var s = new VisionSideSettings();

        // Thresholds
        s.Thresholds.R = TryInt(cfg[$"{sideKey}:Thresholds:R"], s.Thresholds.R);
        s.Thresholds.G = TryInt(cfg[$"{sideKey}:Thresholds:G"], s.Thresholds.G);
        s.Thresholds.B = TryInt(cfg[$"{sideKey}:Thresholds:B"], s.Thresholds.B);

        // ROI border1
        s.RoiBorder1.X = TryInt(cfg[$"{sideKey}:RoiBorder1:X"], s.RoiBorder1.X);
        s.RoiBorder1.Y = TryInt(cfg[$"{sideKey}:RoiBorder1:Y"], s.RoiBorder1.Y);
        s.RoiBorder1.W = TryInt(cfg[$"{sideKey}:RoiBorder1:W"], s.RoiBorder1.W);
        s.RoiBorder1.H = TryInt(cfg[$"{sideKey}:RoiBorder1:H"], s.RoiBorder1.H);

        // MaxPos constants
        s.MaxPos.SearchWidthPx = TryInt(cfg[$"{sideKey}:MaxPos:SearchWidthPx"], s.MaxPos.SearchWidthPx);
        s.MaxPos.Scale = TryDouble(cfg[$"{sideKey}:MaxPos:Scale"], s.MaxPos.Scale);
        s.MaxPos.ExtraOffsetPx = TryInt(cfg[$"{sideKey}:MaxPos:ExtraOffsetPx"], s.MaxPos.ExtraOffsetPx);

        // tmpRect around intersection
        s.TmpRect.OffsetX = TryInt(cfg[$"{sideKey}:TmpRect:OffsetX"], s.TmpRect.OffsetX);
        s.TmpRect.OffsetY = TryInt(cfg[$"{sideKey}:TmpRect:OffsetY"], s.TmpRect.OffsetY);
        s.TmpRect.Width = TryInt(cfg[$"{sideKey}:TmpRect:Width"], s.TmpRect.Width);
        s.TmpRect.Height = TryInt(cfg[$"{sideKey}:TmpRect:Height"], s.TmpRect.Height);
        s.TmpRect.UseAbsStart = TryBool(cfg[$"{sideKey}:TmpRect:UseAbsStart"], s.TmpRect.UseAbsStart);

        // Regression
        s.Regression.ResidualThrPx = TryDouble(cfg[$"{sideKey}:Regression:ResidualThrPx"], s.Regression.ResidualThrPx);

        // Settlement
        s.Settlement.ThrPx = TryDouble(cfg[$"{sideKey}:Settlement:ThrPx"], s.Settlement.ThrPx);
        s.Settlement.Len = TryInt(cfg[$"{sideKey}:Settlement:Len"], s.Settlement.Len);
        s.Settlement.Offset = TryInt(cfg[$"{sideKey}:Settlement:Offset"], s.Settlement.Offset);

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