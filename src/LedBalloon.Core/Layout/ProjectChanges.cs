using System.Text;
using System.Text.Json.Nodes;

namespace LedBalloon.Core.Layout;

/// <summary>
/// What is different about a project since it was last loaded or saved, in words.
/// <para>
/// The "Unsaved changes" label used to say only that something was different, which is no help
/// deciding whether to save or throw it away - especially when the answer is "nothing you did". This
/// says which runs, scenes and looks, and what about them.
/// </para>
/// <para>
/// Worked out from the saved form of the two projects rather than from a log of edits, so it cannot
/// miss an edit made somewhere nobody remembered to report one, and an edit that was undone by hand
/// does not show. Bookkeeping the app writes for itself - addresses, what was published where, the
/// revision - is left out: it changes without anybody doing anything, and is not what the question
/// is about.
/// </para>
/// </summary>
public static class ProjectChanges
{
    /// <summary>Top-level keys that are bookkeeping, or covered by their own line below.</summary>
    private static readonly HashSet<string> NotAchange =
        ["revision", "savedUtc", "schema", "photoOnDevice", "photoPath", "controllers", "segments",
         "scenes", "looks", "palettes", "playlists", "photoHash"];

    /// <summary>Fields on a controller the app keeps up to date by itself.</summary>
    private static readonly HashSet<string> ControllerBookkeeping = ["lastHost", "mdns"];

    /// <summary>
    /// Fields on a scene the app keeps up to date by itself: what it published, and as what.
    /// </summary>
    private static readonly HashSet<string> SceneBookkeeping = ["published", "publishedAs"];

    /// <summary>
    /// Fields on a run that follow from the others - where it starts is the sum of the lengths before
    /// it - so a change there is already said as the change that caused it.
    /// </summary>
    private static readonly HashSet<string> SegmentDerived = ["start", "segmentId"];

    /// <summary>The differences between two projects, one line each, or none.</summary>
    public static IReadOnlyList<string> Describe(LedBalloonProject before, LedBalloonProject after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        return Describe(Document(before), Document(after));
    }

    /// <summary>The project as it would be saved, which is what "unsaved" is measured against.</summary>
    public static JsonObject Document(LedBalloonProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        return JsonNode.Parse(Encoding.UTF8.GetString(ProjectSerialization.ToUtf8(project))) as JsonObject
            ?? [];
    }

    /// <summary>The differences between two saved forms of a project, one line each, or none.</summary>
    public static IReadOnlyList<string> Describe(JsonObject before, JsonObject after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var said = new List<string>();

        Dictionary<string, string> controllerNames = Names(after, "controllers", "key");
        foreach ((string key, string name) in Names(before, "controllers", "key"))
        {
            controllerNames.TryAdd(key, name);
        }

        Dictionary<string, string> runNames = Names(after, "segments", "id");
        foreach ((string key, string name) in Names(before, "segments", "id"))
        {
            runNames.TryAdd(key, name);
        }

        Controllers(before, after, said);
        Runs(before, after, controllerNames, said);
        Scenes(before, after, controllerNames, runNames, said);
        Looks(before, after, said);
        Palettes(before, after, said);
        Named(before, after, "playlists", "Playlist", said);

        if (!Same(before["photoHash"], after["photoHash"]))
        {
            said.Add("A different photo of the house");
        }

        foreach (string key in after.Select(p => p.Key).Union(before.Select(p => p.Key)))
        {
            if (!NotAchange.Contains(key) && !Same(before[key], after[key]))
            {
                said.Add(key switch
                {
                    "name" => $"The house renamed to '{Text(after[key])}'",
                    "paletteNames" => "Palette names taken into the house's palettes",
                    _ => $"Project setting '{key}'",
                });
            }
        }

        return said;
    }

    private static void Controllers(JsonObject before, JsonObject after, List<string> said)
    {
        Dictionary<string, JsonObject> was = ById(before, "controllers", "key");
        Dictionary<string, JsonObject> now = ById(after, "controllers", "key");

        foreach ((string key, JsonObject controller) in now)
        {
            string name = Text(controller["name"]) ?? key;

            if (!was.TryGetValue(key, out JsonObject? old))
            {
                said.Add($"Controller '{name}' added");
                continue;
            }

            string? oldName = Text(old["name"]);

            if (!string.Equals(oldName, Text(controller["name"]), StringComparison.Ordinal))
            {
                said.Add($"Controller '{oldName ?? key}' renamed to '{name}'");
            }

            List<string> other = Differing(old, controller, ControllerBookkeeping, "name");

            if (other.Count > 0)
            {
                said.Add($"Controller '{name}': {Fields(other)}");
            }
        }

        foreach ((string key, JsonObject controller) in was)
        {
            if (!now.ContainsKey(key))
            {
                said.Add($"Controller '{Text(controller["name"]) ?? key}' removed");
            }
        }
    }

    private static void Runs(
        JsonObject before,
        JsonObject after,
        Dictionary<string, string> controllerNames,
        List<string> said)
    {
        Dictionary<string, JsonObject> was = ById(before, "segments", "id");
        Dictionary<string, JsonObject> now = ById(after, "segments", "id");

        foreach ((string id, JsonObject run) in now)
        {
            string name = Text(run["name"]) ?? id;

            if (!was.TryGetValue(id, out JsonObject? old))
            {
                said.Add($"Stretch '{name}' added");
                continue;
            }

            var parts = new List<string>();
            string? oldName = Text(old["name"]);

            if (!string.Equals(oldName, Text(run["name"]), StringComparison.Ordinal))
            {
                parts.Add($"renamed from '{oldName}'");
            }

            if (!Same(old["count"], run["count"]))
            {
                parts.Add($"{Text(old["count"]) ?? "?"} → {Text(run["count"]) ?? "?"} LEDs");
            }

            if (!Same(old["controllerKey"], run["controllerKey"]))
            {
                parts.Add($"moved to {ControllerName(run["controllerKey"], controllerNames)}");
            }

            if (!Same(old["output"], run["output"]))
            {
                parts.Add($"moved to output {Text(run["output"])}");
            }

            if (!Same(old["reverse"], run["reverse"]))
            {
                parts.Add("direction reversed");
            }

            if (!Same(old["path"], run["path"]) || !Same(old["breaks"], run["breaks"]))
            {
                parts.Add("redrawn on the photo");
            }

            List<string> other = Differing(
                old, run, SegmentDerived,
                "name", "count", "controllerKey", "output", "reverse", "path", "breaks");

            if (other.Count > 0)
            {
                parts.Add(Fields(other));
            }

            if (parts.Count > 0)
            {
                said.Add($"Stretch '{name}': {string.Join(", ", parts)}");
            }
        }

        foreach ((string id, JsonObject run) in was)
        {
            if (!now.ContainsKey(id))
            {
                said.Add($"Stretch '{Text(run["name"]) ?? id}' removed");
            }
        }
    }

    private static void Scenes(
        JsonObject before,
        JsonObject after,
        Dictionary<string, string> controllerNames,
        Dictionary<string, string> runNames,
        List<string> said)
    {
        Dictionary<string, JsonObject> was = ById(before, "scenes", "id");
        Dictionary<string, JsonObject> now = ById(after, "scenes", "id");
        Dictionary<string, string> playlistNames = Names(after, "playlists", "id");

        foreach ((string id, JsonObject scene) in now)
        {
            string name = Text(scene["name"]) ?? id;

            if (!was.TryGetValue(id, out JsonObject? old))
            {
                said.Add($"Scene '{name}' added");
                continue;
            }

            var parts = new List<string>();
            string? oldName = Text(old["name"]);

            if (!string.Equals(oldName, Text(scene["name"]), StringComparison.Ordinal))
            {
                parts.Add($"renamed from '{oldName}'");
            }

            // Brightness is per controller, so say whose.
            JsonObject oldBright = old["brightnessByController"] as JsonObject ?? [];
            JsonObject newBright = scene["brightnessByController"] as JsonObject ?? [];

            foreach (string key in newBright.Select(p => p.Key).Union(oldBright.Select(p => p.Key)))
            {
                if (!Same(oldBright[key], newBright[key]))
                {
                    parts.Add($"{ControllerName(key, controllerNames)} brightness " +
                              $"{Percent(oldBright[key])} → {Percent(newBright[key])}");
                }
            }

            // Then which runs look different, by name rather than by what each field became: the
            // reader wants to know where to look, and the scene's own panel says the rest.
            JsonObject oldRuns = old["segments"] as JsonObject ?? [];
            JsonObject newRuns = scene["segments"] as JsonObject ?? [];

            List<string> runs =
            [
                .. newRuns.Select(p => p.Key).Union(oldRuns.Select(p => p.Key))
                    .Where(key => !Same(oldRuns[key], newRuns[key]))
                    .Select(key => runNames.TryGetValue(key, out string? run) ? run : key),
            ];

            if (runs.Count > 0)
            {
                parts.Add(string.Join(", ", runs));
            }

            JsonObject oldLists = old["playlists"] as JsonObject ?? [];
            JsonObject newLists = scene["playlists"] as JsonObject ?? [];

            foreach (string key in newLists.Select(p => p.Key).Union(oldLists.Select(p => p.Key)))
            {
                if (!Same(oldLists[key], newLists[key]))
                {
                    string where = ControllerName(key, controllerNames);

                    parts.Add(Text(newLists[key]) is { } list
                        ? $"{where} runs the playlist '{(playlistNames.TryGetValue(list, out string? called) ? called : list)}'"
                        : $"{where} shows its own effects");
                }
            }

            List<string> other = Differing(
                old, scene, SceneBookkeeping, "name", "brightnessByController", "segments", "playlists");

            if (other.Count > 0)
            {
                parts.Add(Fields(other));
            }

            if (parts.Count > 0)
            {
                said.Add($"Scene '{name}': {string.Join("; ", parts)}");
            }
        }

        foreach ((string id, JsonObject scene) in was)
        {
            if (!now.ContainsKey(id))
            {
                said.Add($"Scene '{Text(scene["name"]) ?? id}' removed");
            }
        }
    }

    private static void Looks(JsonObject before, JsonObject after, List<string> said) =>
        Named(before, after, "looks", "Look", said);

    /// <summary>The house's palettes, said the same way as its looks.</summary>
    private static void Palettes(JsonObject before, JsonObject after, List<string> said) =>
        Named(before, after, "palettes", "Palette", said);

    /// <summary>Added, removed, renamed or changed, for a list of named things kept by id.</summary>
    private static void Named(JsonObject before, JsonObject after, string list, string label, List<string> said)
    {
        Dictionary<string, JsonObject> was = ById(before, list, "id");
        Dictionary<string, JsonObject> now = ById(after, list, "id");

        foreach ((string id, JsonObject item) in now)
        {
            string name = Text(item["name"]) ?? id;

            if (!was.TryGetValue(id, out JsonObject? old))
            {
                said.Add($"{label} '{name}' added");
            }
            else if (!Same(old, item))
            {
                string? oldName = Text(old["name"]);

                said.Add(string.Equals(oldName, Text(item["name"]), StringComparison.Ordinal)
                    ? $"{label} '{name}' changed"
                    : $"{label} '{oldName}' renamed to '{name}'");
            }
        }

        foreach ((string id, JsonObject item) in was)
        {
            if (!now.ContainsKey(id))
            {
                said.Add($"{label} '{Text(item["name"]) ?? id}' removed");
            }
        }
    }

    /// <summary>The keys that differ between two objects, other than the ones named.</summary>
    private static List<string> Differing(
        JsonObject before, JsonObject after, HashSet<string> ignored, params string[] handled) =>
    [
        .. after.Select(p => p.Key).Union(before.Select(p => p.Key))
            .Where(key => !ignored.Contains(key) && !handled.Contains(key) && !Same(before[key], after[key])),
    ];

    private static string Fields(List<string> keys) => string.Join(", ", keys) + " changed";

    private static Dictionary<string, JsonObject> ById(JsonObject document, string list, string idKey)
    {
        var found = new Dictionary<string, JsonObject>(StringComparer.Ordinal);

        if (document[list] is JsonArray items)
        {
            foreach (JsonObject item in items.OfType<JsonObject>())
            {
                if (Text(item[idKey]) is { } id)
                {
                    found.TryAdd(id, item);
                }
            }
        }

        return found;
    }

    private static Dictionary<string, string> Names(JsonObject document, string list, string idKey) =>
        ById(document, list, idKey)
            .Where(p => Text(p.Value["name"]) is { Length: > 0 })
            .ToDictionary(p => p.Key, p => Text(p.Value["name"])!, StringComparer.OrdinalIgnoreCase);

    private static string ControllerName(JsonNode? key, Dictionary<string, string> names) =>
        Text(key) is { } k ? ControllerName(k, names) : "no controller";

    private static string ControllerName(string key, Dictionary<string, string> names) =>
        names.TryGetValue(key, out string? name) ? name : key;

    private static string Percent(JsonNode? brightness) =>
        brightness is JsonValue value && value.TryGetValue(out int raw)
            ? $"{(int)Math.Round(raw * 100 / 255d)}%"
            : "unset";

    private static bool Same(JsonNode? a, JsonNode? b) => JsonNode.DeepEquals(a, b);

    private static string? Text(JsonNode? node) =>
        node is JsonValue value
            ? value.TryGetValue(out string? s) ? s : value.ToJsonString()
            : null;
}
