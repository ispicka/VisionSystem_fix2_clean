using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vision.Core;
using Vision.Service.Composition;
using Vision.Service.State;

static int TryInt(string? s, int fallback) => int.TryParse(s, out var v) ? v : fallback;
static short TryShort(string? s, short fallback) => short.TryParse(s, out var v) ? v : fallback;
static bool TryBool(string? s, bool fallback) => bool.TryParse(s, out var v) ? v : fallback;

static PlcHandshakeTimings ReadTimings(IConfiguration cfg)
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

var host = Host.CreateDefaultBuilder(args)
    .ConfigureAppConfiguration(cfg =>
    {
        cfg.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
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

        services.AddVisionEngine(plcIp, camSource, plcDbNumber: dbNumber, plcRack: rack, plcSlot: slot, plcTimings: timings);
    })
    .ConfigureLogging(logging =>
    {
        logging.ClearProviders();
        logging.AddConsole();
    })
    .Build();

var state = host.Services.GetRequiredService<AppState>();
var modeStr = host.Services.GetRequiredService<IConfiguration>()["Mode"] ?? "Manual";
state.Mode = Enum.TryParse<ControlMode>(modeStr, ignoreCase: true, out var m) ? m : ControlMode.Manual;
state.AddMsg($"Mode = {state.Mode}");

// Periodic status print
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
_ = Task.Run(async () =>
{
    while (!lifetime.ApplicationStopping.IsCancellationRequested)
    {
        var snap = state.Snapshot();
        Console.WriteLine($"{snap.Timestamp:HH:mm:ss} PLC={(snap.Plc.Connected ? "OK" : "DOWN")} Mode={snap.Mode} Gap={(snap.LastGap is null ? "n/a" : $"{snap.LastGap.LeftGapMm:F2}/{snap.LastGap.RightGapMm:F2}")} Act={(snap.LastAction?.Action.ToString() ?? "n/a")}");
        await Task.Delay(1000);
    }
});

await host.RunAsync();
