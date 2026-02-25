using System;
using Vision.IO.Cameras.Providers;

namespace Vision.IO.Cameras;

public static class CameraProviderFactory
{
    public static ICameraProvider Create(string source)
    {
#if RPI
        return new RpiCameraProvider();
#elif PC
        return new FileFolderCameraProvider(source);
#else
        // Safe fallback (should not happen if csproj sets PC by default)
        return new FileFolderCameraProvider(source);
#endif
    }
}
