using System.Text.Json;
using System.Text.Json.Serialization;

namespace CsScenario;

internal sealed class ScenarioCatalog(string directory)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<BotBehavior>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public string[] List(string map)
    {
        var folder = Path.Combine(directory, ScenarioNames.MapDirectory(map));
        if (!Directory.Exists(folder)) return [];

        return Directory.EnumerateFiles(folder, "*.json")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(IsScenarioId)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    public ScenarioDefinition Load(string map, string id)
    {
        var path = PathFor(map, id);
        if (!File.Exists(path)) throw new InvalidOperationException($"No scenario '{id}' on this map.");

        using var stream = File.OpenRead(path);
        if (stream.Length > 64 * 1024) throw new InvalidDataException($"Scenario '{id}' exceeds 64 KiB.");
        var scenario = JsonSerializer.Deserialize<ScenarioDefinition>(stream, Json)
            ?? throw new InvalidDataException($"Scenario '{id}' is empty.");
        if (scenario.Id != id || !string.Equals(scenario.Map, map, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Scenario '{id}' does not match its saved ID or the current map.");
        scenario.Validate();
        return scenario;
    }

    public void Save(ScenarioDefinition scenario, bool overwrite)
    {
        scenario.Validate();
        var path = PathFor(scenario.Map, scenario.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, scenario, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static bool IsScenarioId(string id)
    {
        try { return id == ScenarioNames.Id(id); }
        catch (ArgumentException) { return false; }
    }

    private string PathFor(string map, string id) => Path.Combine(directory, ScenarioNames.MapDirectory(map), ScenarioNames.Id(id) + ".json");
}
