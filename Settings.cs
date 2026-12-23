using System.IO;
using System.Text.Json;

namespace DtekWidget;

/// <summary>Stored next to the exe in data\settings.json.</summary>
public sealed class Settings
{
    public string Street { get; set; } = "";
    public string House { get; set; } = "";
    /// <summary>Last known queue ("GPV43.1"). The site only names it while an outage is on, so it is remembered.</summary>
    public string Group { get; set; } = "";
    /// <summary>Queue of the entrance lights and the lift (they run on another feed). Empty = not shown.</summary>
    public string? EntranceGroup { get; set; } = "";
    /// <summary>Queues still possible for the lift after "works / doesn't work" answers (null = not narrowed).</summary>
    public List<string>? LiftCandidates { get; set; }
    public int LiftObservations { get; set; }
    /// <summary>More queues to follow, each with the user's label (e.g. from the Kyiv Digital app).</summary>
    public List<ExtraLine> ExtraLines { get; set; } = new();
    /// <summary>Every queue the site has ever named for this house (it switches between cables).</summary>
    public List<string> HouseGroupsSeen { get; set; } = new();
    public int RefreshMinutes { get; set; } = 10;
    /// <summary>Where to take the weather for the history (Kyiv by default).</summary>
    public double Latitude { get; set; } = 50.45;
    public double Longitude { get; set; } = 30.52;
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public bool Topmost { get; set; } = true;
    public bool ShowWidget { get; set; } = true;
    public bool ShowTaskbarBadge { get; set; } = true;

    public static string DataDir { get; } = Path.Combine(AppContext.BaseDirectory, "data");
    private static string FilePath => Path.Combine(DataDir, "settings.json");
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Opts) ?? new Settings();
        }
        catch { }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Opts));
        }
        catch { }
    }
}
