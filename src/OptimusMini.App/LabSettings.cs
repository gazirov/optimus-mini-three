using System.IO;
using System.Text.Json;
using OptimusMini.Protocol;

namespace OptimusMini.App;

public sealed record LabSettings
{
    public int SchemaVersion { get; init; } = 1;
    public string PortName { get; init; } = "";
    public bool UseSimulator { get; init; } = true;
    public string? TransportMode { get; init; }
    public string UsbGuidText { get; init; } = "";
    public bool Dtr { get; init; }
    public bool Rts { get; init; }
    public bool TwoStopBits { get; init; }
    public int Brightness { get; init; } = 20;
    public byte[][] Frames { get; init; } = Enumerable.Range(1, 3).Select(TestImages.Orientation).ToArray();

    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptimusMini");
    public static string FilePath => Path.Combine(DirectoryPath, "lab-settings.json");

    public static LabSettings Load()
    {
        if (!File.Exists(FilePath)) return new LabSettings();
        if (new FileInfo(FilePath).Length > 1024 * 1024) throw new InvalidDataException("Settings exceed 1 MiB.");
        var settings = JsonSerializer.Deserialize<LabSettings>(File.ReadAllText(FilePath))
                       ?? throw new InvalidDataException("Empty settings.");
        if (settings.SchemaVersion != 1 || settings.Brightness is not (20 or 40 or 60) ||
            (settings.TransportMode is not null and not ("Simulator" or "COM" or "WinUSB (HX)")) ||
            settings.Frames is null || settings.Frames.Length != 3 ||
            settings.Frames.Any(x => x is null || x.Length != ProtocolCodec.RgbFrameLength))
            throw new InvalidDataException("Unsupported or invalid settings. Default configuration was loaded.");
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, FilePath, overwrite: true);
    }
}
