using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vision.UI.Settings;

public static class UserAppSettingsStore
{
    // Windows: C:\Users\<user>\AppData\Roaming\KERN\VisionSystem\appsettings.user.json
    // Linux:   ~/.config/KERN/VisionSystem/appsettings.user.json
    public static string GetUserSettingsPath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dir = Path.Combine(baseDir, "KERN", "VisionSystem");
        return Path.Combine(dir, "appsettings.user.json");
    }

    public static UserAppSettings LoadOrDefault(string? path = null)
    {
        path ??= GetUserSettingsPath();
        try
        {
            if (!File.Exists(path))
                return new UserAppSettings();

            var json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize<UserAppSettings>(json, JsonOptions());
            return loaded ?? new UserAppSettings();
        }
        catch
        {
            return new UserAppSettings();
        }
    }

    public static void Save(UserAppSettings settings, string? path = null)
    {
        path ??= GetUserSettingsPath();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(settings, JsonOptions());
        File.WriteAllText(path, json);
    }

    private static JsonSerializerOptions JsonOptions()
        => new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNamingPolicy = null // keep C# property names (Plc, Ip, DbNumber...)
        };
}
