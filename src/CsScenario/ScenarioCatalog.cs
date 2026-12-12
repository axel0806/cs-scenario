using System.Text.Json;
using System.Text.Json.Serialization;

namespace CsScenario;

internal sealed class ScenarioCatalog(string directory)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters =
        {
            new JsonStringEnumConverter<BotBehavior>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<PostReplayMode>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
        }
    };

    public string[] List(string map) => ListSavedIds(Path.Combine(directory, ScenarioNames.MapDirectory(map)));

    public bool Exists(string map, string id) => File.Exists(PathFor(map, id));

    public void Delete(string map, string id) => File.Delete(PathFor(map, id));

    internal static string[] ListSavedIds(string folder, int? limit = null)
    {
        if (!Directory.Exists(folder)) return [];

        var files = Directory.EnumerateFiles(folder, "*.json");
        if (limit is { } max)
        {
            var bounded = files.Take(max + 1).ToArray();
            if (bounded.Length > max) throw new InvalidDataException($"This map has more than {max} playlist files.");
            files = bounded;
        }

        return files
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(IsScenarioId)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    public ScenarioDefinition Load(string map, string id)
    {
        var scenario = ReadSaved<ScenarioDefinition>(PathFor(map, id), "Scenario", id);
        if (scenario.Id != id || !string.Equals(scenario.Map, map, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Scenario '{id}' does not match its saved ID or the current map.");
        scenario.Validate();
        return scenario;
    }

    public void Save(ScenarioDefinition scenario, bool overwrite)
    {
        scenario.Validate();
        WriteSaved(PathFor(scenario.Map, scenario.Id), scenario, overwrite);
    }

    internal static T ReadSaved<T>(string path, string kind, string id) where T : class
    {
        if (!File.Exists(path)) throw new InvalidOperationException($"No {kind.ToLowerInvariant()} '{id}' on this map.");

        using var stream = File.OpenRead(path);
        if (stream.Length > 64 * 1024) throw new InvalidDataException($"{kind} '{id}' exceeds 64 KiB.");
        return JsonSerializer.Deserialize<T>(stream, Json) ?? throw new InvalidDataException($"{kind} '{id}' is empty.");
    }

    internal static void WriteSaved<T>(string path, T value, bool overwrite)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Json);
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
