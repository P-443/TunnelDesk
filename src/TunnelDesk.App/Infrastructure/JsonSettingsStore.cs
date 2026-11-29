using System.IO;
using System.Net;
using System.Text.Json;

namespace TunnelDesk.App.Infrastructure;

public sealed class JsonSettingsStore
{
    private readonly string _path;

    public JsonSettingsStore()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TunnelDesk");
        Directory.CreateDirectory(root);
        _path = Path.Combine(root, "settings.json");
    }

    public AppSettings Load()
    {
        if (!File.Exists(_path))
        {
            return new AppSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path)) ?? new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        var temp = _path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, _path, overwrite: true);
    }
}

public sealed record AppSettings
{
    public string BindAddress { get; init; } = IPAddress.Loopback.ToString();
    public int Port { get; init; } = 2222;
    public string? OutboundSourceAddress { get; init; }
    public int Version { get; init; } = 1;
}
