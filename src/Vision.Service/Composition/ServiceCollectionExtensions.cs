using Microsoft.Extensions.DependencyInjection;
using Vision.Core;
using Vision.IO.Cameras;
using Vision.IO.Plc;
using Vision.Service.Services;
using Vision.Service.State;

namespace Vision.Service.Composition;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddVisionEngine(
        this IServiceCollection services,
        string plcIp,
        string cameraSource,
        int plcDbNumber = 1121,
        short plcRack = 0,
        short plcSlot = 2,
        PlcHandshakeTimings? plcTimings = null,
        VisionSideSettings? visionLeft = null,
        VisionSideSettings? visionRight = null)
    {
        services.AddSingleton<AppState>();

        services.AddSingleton<IPlcClient>(_ => new S7NetPlcClient(plcIp, rack: plcRack, slot: plcSlot, dbNumber: plcDbNumber, timings: plcTimings));
        services.AddSingleton<ICameraProvider>(_ => CameraProviderFactory.Create(cameraSource));

        visionLeft ??= new VisionSideSettings();
        visionRight ??= new VisionSideSettings();

        services.AddSingleton<ILeftGapDetector>(_ => new KernLeftGapDetector(visionLeft));
        services.AddSingleton<IRightGapDetector>(_ => new KernRightGapDetector(visionRight));

        services.AddHostedService<EngineHostedService>();

        return services;
    }
}
