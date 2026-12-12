using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LedBalloon.Core.Layout;

/// <summary>
/// Everything LedBalloon knows about one installation: the controllers, the runs of LED wired to
/// them, the photo they are drawn on, and the saved looks.
/// <para>
/// A house is not a controller. Lights round a roofline may be split across two boxes for no reason
/// other than how far a wire reaches, so segments here carry the controller that drives them and
/// the project spans all of them. Nothing above this layer needs to think about which box a run is
/// plugged into.
/// </para>
/// </summary>
public sealed class LedBalloonProject
{
    /// <summary>
    /// The format this file was written in. Bumped only when a change would misread an older file.
    /// <para>
    /// Adding fields does not need a bump: unknown properties are ignored on read and missing ones
    /// take their defaults. Renaming or repurposing one does, and then a project written by a newer
    /// build is refused rather than quietly mangled by an older one.
    /// </para>
    /// </summary>
    /// <summary>
    /// The shape of the stored file.
    /// <para>
    /// 1 stored a slice per controller: each box held only its own runs. 2 mirrors the whole house
    /// onto every box, which is what makes any one of them enough to rebuild it. Loading a 1 unions
    /// the slices exactly as before; the next save writes the current schema everywhere and the
    /// question goes away.
    /// </para>
    /// <para>
    /// 3 gives each scene a brightness per controller instead of one for the house. A 2 is read by
    /// spreading its single number across the controllers, which is what that number meant. The
    /// bump matters because an older build would read a 3, understand no brightness at all, and
    /// write the scene back without one.
    /// </para>
    /// <para>
    /// 4 keeps the house's custom palettes in the layout and has scenes and looks refer to them by a
    /// house number from 1000 up. An older build would send that number to a controller as it is,
    /// which means nothing there, and would drop the palettes when it wrote the file back.
    /// </para>
    /// <para>
    /// 5 adds playlists. An older build would drop them, and write the scenes that run one back to
    /// the controllers as still pictures.
    /// </para>
    /// </summary>
    public const int CurrentSchema = 5;

    /// <summary>The first schema that mirrors rather than slices.</summary>
    public const int MirroredSchema = 2;

    [JsonPropertyName("schema")] public int Schema { get; set; } = CurrentSchema;

    [JsonPropertyName("name")] public string Name { get; set; } = "My House";

    /// <summary>
    /// Bumped on every save. When copies of this project are found on several controllers, the
    /// highest revision wins — which is how one person's setup reaches everyone else's machine
    /// without anything being shared by hand.
    /// </summary>
    [JsonPropertyName("revision")] public int Revision { get; set; }

    /// <summary>When this revision was written, for showing and for breaking revision ties.</summary>
    [JsonPropertyName("savedUtc")] public DateTimeOffset? SavedUtc { get; set; }

    /// <summary>The controllers this house is wired to, keyed by MAC.</summary>
    [JsonPropertyName("controllers")] public List<ControllerRef> Controllers { get; set; } = [];

    /// <summary>
    /// The photo the segments are drawn on, relative to the project file so the folder stays
    /// portable between machines.
    /// </summary>
    [JsonPropertyName("photoPath")] public string? PhotoPath { get; set; }

    /// <summary>
    /// Content hash of the house photo. The photo is identified by what it is, never by where it
    /// lives, so a layout can move between machines without anyone agreeing on a file path.
    /// </summary>
    [JsonPropertyName("photoHash")] public string? PhotoHash { get; set; }

    /// <summary>
    /// False when the photo was too large for the controllers and lives only in each machine's
    /// local cache. The layout still syncs; the picture has to be shared once.
    /// </summary>
    [JsonPropertyName("photoOnDevice")] public bool PhotoOnDevice { get; set; }

    [JsonPropertyName("segments")] public List<Segment> Segments { get; set; } = [];

    /// <summary>
    /// Named appearances, each defined once and worn by as many segments in as many scenes as you
    /// like.
    /// </summary>
    [JsonPropertyName("looks")] public List<Look> Looks { get; set; } = [];

    /// <summary>Named appearances for the whole house.</summary>
    [JsonPropertyName("scenes")] public List<Scene> Scenes { get; set; } = [];

    /// <summary>Scenes shown one after another, for a scene to have a controller run.</summary>
    [JsonPropertyName("playlists")] public List<Playlist> Playlists { get; set; } = [];

    /// <summary>
    /// The house's own palettes, the same on every controller. See <see cref="HousePalette"/>.
    /// </summary>
    [JsonPropertyName("palettes")] public List<HousePalette> Palettes { get; set; } = [];

    /// <summary>
    /// Each controller's palette files as last read, so a palette number read off a controller can
    /// be turned into the house's. Not part of the file: it is what the controllers hold right now.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, List<byte[]>>? ControllerPaletteFiles { get; set; }

    /// <summary>A palette number read off a controller, as this house means it.</summary>
    public int? PaletteFromController(string? controllerKey, int? paletteId) =>
        HousePalettes.ToHouse(
            this,
            controllerKey is not null && ControllerPaletteFiles is { } all &&
            all.TryGetValue(controllerKey, out List<byte[]>? files)
                ? files
                : null,
            paletteId);

    /// <summary>
    /// What this house called each controller's own uploaded palettes, before they were the house's.
    /// Read once, to name them as they are taken in, and empty after that.
    /// </summary>
    /// <remarks>
    /// Kept here because there is nowhere on the controller to keep it. WLED stores a custom palette
    /// as <c>paletteN.json</c> and knows it only by a number counted down from 255, so its own UI
    /// calls them "Custom 0" and up. A file can be given an extra key and the firmware does preserve
    /// it - that was tried - but WLED's own palette editor rewrites the file and would drop it, so
    /// the name would survive exactly until somebody edited the palette the other way.
    /// <para>
    /// Keyed by controller as well as id, because the id is a position in that controller's own file
    /// list. 254 is North's second palette and South's second palette, and those are two different
    /// gradients with two different names.
    /// </para>
    /// </remarks>
    [JsonPropertyName("paletteNames")] public List<PaletteName> PaletteNames { get; set; } = [];

    /// <summary>What this house calls that palette, or null when it has not been named.</summary>
    public string? NameForPalette(string? controllerKey, int paletteId) =>
        PaletteNames.FirstOrDefault(p =>
            p.PaletteId == paletteId && KeyEquals(p.ControllerKey, controllerKey))?.Name;

    /// <summary>
    /// Names a palette, or forgets the name when given nothing.
    /// </summary>
    public void NamePalette(string? controllerKey, int paletteId, string? name)
    {
        PaletteNames.RemoveAll(p =>
            p.PaletteId == paletteId && KeyEquals(p.ControllerKey, controllerKey));

        if (name is { Length: > 0 } called && controllerKey is { Length: > 0 } key)
        {
            PaletteNames.Add(new PaletteName
            {
                ControllerKey = key,
                PaletteId = paletteId,
                Name = called.Trim(),
            });
        }
    }

    /// <summary>The named look with this id, or null.</summary>
    public Look? FindLook(string? id) =>
        id is null ? null : Looks.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.Ordinal));

    /// <summary>The scene with this id, or null.</summary>
    public Scene? FindScene(string? id) =>
        id is null ? null : Scenes.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

    /// <summary>The playlist with this id, or null.</summary>
    public Playlist? FindPlaylist(string? id) =>
        id is null ? null : Playlists.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));

    /// <summary>True when a scene has anything to say about a controller.</summary>
    public bool Covers(Scene scene, string controllerKey)
    {
        ArgumentNullException.ThrowIfNull(scene);

        return PlaylistPlan.For(this, scene, controllerKey) is { } playlist
            ? PlaylistPlan.On(this, playlist, controllerKey).Count > 0
            : scene.Mentions(SegmentsOn(controllerKey).Select(segment => segment.Id));
    }

    /// <summary>
    /// What a segment actually wears: the named look this entry points at, or the entry itself when
    /// it is a one-off.
    /// <para>
    /// A reference to a look that has since been deleted falls back to the entry's own fields, which
    /// are empty — so the segment goes dark rather than inheriting something arbitrary.
    /// </para>
    /// </summary>
    public Appearance Wearing(SceneEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return FindLook(entry.LookId) ?? (Appearance)entry;
    }

    /// <summary>How many scenes wear a given look, which is what makes editing one reach backwards.</summary>
    public int ScenesWearing(string lookId) =>
        Scenes.Count(scene => scene.Segments.Values.Any(e =>
            string.Equals(e.LookId, lookId, StringComparison.Ordinal)));

    /// <summary>The named look that says exactly this, or null when nothing does.</summary>
    public Look? LookMatching(Appearance appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        return Looks.FirstOrDefault(look => look.Matches(appearance));
    }

    /// <summary>
    /// Points a scene's one-off entries at the named looks that say the same thing.
    /// <para>
    /// Run after capturing a house. Without it a segment already showing "Warm white" would be
    /// written down as another copy of that description, and editing the look afterwards would
    /// reach every scene except the ones captured from it — which is exactly backwards.
    /// </para>
    /// </summary>
    /// <returns>How many entries became references.</returns>
    public int BindLooks(Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);

        int bound = 0;

        foreach (SceneEntry entry in scene.Segments.Values)
        {
            if (entry.LookId is not null || LookMatching(entry) is not { } look)
            {
                continue;
            }

            // The fields are cleared, so the reference is the only description. Leaving them would
            // be two answers to one question, and the stale one would win the day the look changed.
            new Appearance().CopyTo(entry);
            entry.LookId = look.Id;
            bound++;
        }

        return bound;
    }

    /// <summary>
    /// A look name nothing else is using, for the same reason scene names have to be unique: the
    /// name is how a person tells two of them apart.
    /// </summary>
    public string UniqueLookName(string wanted, string? ignoringId = null)
    {
        string trimmed = string.IsNullOrWhiteSpace(wanted) ? "Look" : wanted.Trim();

        bool Taken(string candidate) => Looks.Any(l =>
            !string.Equals(l.Id, ignoringId, StringComparison.Ordinal) &&
            string.Equals(l.Name.Trim(), candidate, StringComparison.OrdinalIgnoreCase));

        if (!Taken(trimmed))
        {
            return trimmed;
        }

        for (int n = 2; ; n++)
        {
            string candidate = $"{trimmed} {n}";
            if (!Taken(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// A scene name nothing else is using, by adding a number until it is free.
    /// <para>
    /// Names have to be unique because publishing matches by name: two scenes called the same thing
    /// would fight over one preset slot on every controller, each overwriting the other on
    /// alternate saves.
    /// </para>
    /// </summary>
    /// <param name="ignoringId">A scene allowed to keep its own name, when one is being renamed.</param>
    public string UniqueSceneName(string wanted, string? ignoringId = null)
    {
        string trimmed = string.IsNullOrWhiteSpace(wanted) ? "Scene" : wanted.Trim();

        bool Taken(string candidate) => Scenes.Any(s =>
            !string.Equals(s.Id, ignoringId, StringComparison.Ordinal) &&
            string.Equals(s.Name.Trim(), candidate, StringComparison.OrdinalIgnoreCase));

        if (!Taken(trimmed))
        {
            return trimmed;
        }

        for (int n = 2; ; n++)
        {
            string candidate = $"{trimmed} {n}";
            if (!Taken(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>True once there is enough here to stop asking about hardware and start lighting.</summary>
    [JsonIgnore]
    public bool IsConfigured => Segments.Count > 0;

    /// <summary>Total LEDs across every controller.</summary>
    [JsonIgnore]
    public int TotalLeds => Segments.Sum(s => s.Count);

    public Segment? FindSegment(string id) =>
        Segments.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

    public ControllerRef? FindController(string? key) =>
        key is null ? null : Controllers.FirstOrDefault(c => KeyEquals(c.Key, key));

    /// <summary>Adds a controller if it is new, and returns the stored record either way.</summary>
    public ControllerRef RegisterController(string key, string? host, string? mdns, string? factoryName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        ControllerRef? existing = FindController(key);
        if (existing is null)
        {
            existing = new ControllerRef { Key = key.ToLowerInvariant() };
            Controllers.Add(existing);
        }

        existing.LastHost = host ?? existing.LastHost;
        existing.MdnsHost = mdns ?? existing.MdnsHost;

        // Only seed the name; never overwrite one the user chose.
        if (string.IsNullOrWhiteSpace(existing.Name) && !string.IsNullOrWhiteSpace(factoryName))
        {
            existing.Name = factoryName;
        }

        return existing;
    }

    /// <summary>
    /// The segments driven by one controller, in wiring order: output by output, and within an
    /// output in the order they are chained.
    /// <para>
    /// Order comes from <see cref="Segments"/> itself rather than from the stored starts, because
    /// the starts are worked out from this order and sorting by them would be circular. Loading
    /// normalises the list into address order once, so the two always agree.
    /// </para>
    /// </summary>
    public IReadOnlyList<Segment> SegmentsOn(string controllerKey) =>
        [.. Segments
            .Select((segment, index) => (Segment: segment, Index: index))
            .Where(x => KeyEquals(x.Segment.ControllerKey, controllerKey))
            .OrderBy(x => x.Segment.Output <= 0 ? int.MaxValue : x.Segment.Output)
            .ThenBy(x => x.Index)
            .Select(x => x.Segment)];

    /// <summary>The segments plugged into one output of one controller, in the order they chain.</summary>
    public IReadOnlyList<Segment> SegmentsOn(string controllerKey, int output) =>
        [.. SegmentsOn(controllerKey).Where(s => Math.Max(1, s.Output) == output)];

    /// <summary>Every controller key that has segments assigned to it.</summary>
    public IReadOnlyList<string> ActiveControllerKeys() =>
        [.. Segments
            .Where(s => !string.IsNullOrWhiteSpace(s.ControllerKey))
            .Select(s => s.ControllerKey!.ToLowerInvariant())
            .Distinct()];

    /// <summary>
    /// The WLED segment id this run drives. Numbered per controller, because segment ids are only
    /// unique within one device.
    /// </summary>
    public int WledSegmentIdFor(Segment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);

        if (segment.SegmentId is { } explicitId)
        {
            return explicitId;
        }

        IReadOnlyList<Segment> siblings = SegmentsOn(segment.ControllerKey ?? string.Empty);
        int index = siblings.ToList().FindIndex(s => ReferenceEquals(s, segment));
        return index < 0 ? 0 : index;
    }

    /// <summary>
    /// Works out where every run on a controller starts, output by output.
    /// <para>
    /// This is the whole placement model in one method. A WS281x strip has no addressing - data is
    /// shifted down the chain and each LED takes the first 24 bits it sees - so the runs on one
    /// output are end to end in the order they are wired, and an output begins where the outputs
    /// before it finish. Everything here is therefore arithmetic on the lengths, and the lengths
    /// are the one thing a person actually knows: they counted them.
    /// </para>
    /// <para>
    /// Because nothing else is typed, an overlap or a gap cannot be expressed. There was
    /// previously a pile of machinery to detect them, push runs out of each other's way and offer
    /// to close what was left, and none of it is needed once the numbers are worked out instead of
    /// entered.
    /// </para>
    /// </summary>
    public void Reflow(string controllerKey)
    {
        int next = 0;

        foreach (IGrouping<int, Segment> output in SegmentsOn(controllerKey)
                     .GroupBy(s => Math.Max(1, s.Output))
                     .OrderBy(g => g.Key))
        {
            foreach (Segment segment in output)
            {
                segment.Start = next;
                next += segment.Count;
            }
        }
    }

    /// <summary>Works out every controller.</summary>
    public void ReflowAll()
    {
        foreach (string key in ActiveControllerKeys())
        {
            Reflow(key);
        }
    }

    /// <summary>
    /// How long each of a controller's outputs is, according to the runs plugged into it.
    /// <para>
    /// The other direction from the one you might expect: the controller's configured length is not
    /// a limit the runs have to fit inside, it is a setting that should agree with them. If you
    /// counted eight LEDs on the porch then that output has eight more LEDs on it than the setting
    /// says, and the setting is what is wrong. Saving writes these back.
    /// </para>
    /// </summary>
    public IReadOnlyList<(int Number, int Length)> OutputLengths(string controllerKey) =>
        [.. SegmentsOn(controllerKey)
            .GroupBy(s => Math.Max(1, s.Output))
            .OrderBy(g => g.Key)
            .Select(g => (g.Key, g.Sum(s => s.Count)))];

    /// <summary>
    /// Fills in which output each run is plugged into, for layouts written before outputs were
    /// modelled, by reading it back out of the start that was stored at the time.
    /// </summary>
    public void AssignOutputs(string controllerKey, IReadOnlyList<LedBus> wiring)
    {
        ArgumentNullException.ThrowIfNull(wiring);

        if (wiring.Count == 0)
        {
            return;
        }

        foreach (Segment segment in Segments.Where(s =>
                     KeyEquals(s.ControllerKey, controllerKey) && s.Output <= 0))
        {
            int number = 1;

            for (int i = 0; i < wiring.Count; i++)
            {
                if (segment.Start >= wiring[i].Start && segment.Start < wiring[i].StopExclusive)
                {
                    number = i + 1;
                    break;
                }
            }

            segment.Output = number;
        }
    }

    /// <summary>
    /// Moves a run one place along the output it is on. Returns false when it is already at the end.
    /// </summary>
    public bool MoveWithinOutput(Segment segment, int delta)
    {
        ArgumentNullException.ThrowIfNull(segment);

        IReadOnlyList<Segment> siblings = SegmentsOn(segment.ControllerKey ?? string.Empty,
            Math.Max(1, segment.Output));

        int at = IndexOf(siblings, segment);
        int to = at + delta;

        if (at < 0 || to < 0 || to >= siblings.Count)
        {
            return false;
        }

        // Order lives in the project's own list, so the swap has to happen there.
        int here = Segments.IndexOf(segment);
        int there = Segments.IndexOf(siblings[to]);

        (Segments[here], Segments[there]) = (Segments[there], Segments[here]);

        Reflow(segment.ControllerKey ?? string.Empty);
        return true;
    }

    /// <summary>
    /// Puts a run on an output at a given place in the chain, moving it between outputs if that is
    /// what is being asked.
    /// <para>
    /// Order lives in <see cref="Segments"/> itself, so placing a run means taking it out of that
    /// list and putting it back somewhere else. The alternative - a position number stored on each
    /// run - is a second copy of the same fact, and two copies of a fact drift.
    /// </para>
    /// </summary>
    /// <param name="index">
    /// Where it should land among the runs already on that output, counting from the controller.
    /// Past the end simply means last.
    /// </param>
    public void PlaceOnOutput(Segment segment, int output, int index)
    {
        ArgumentNullException.ThrowIfNull(segment);

        string key = segment.ControllerKey ?? string.Empty;
        output = Math.Max(1, output);

        Segments.Remove(segment);
        segment.Output = output;

        IReadOnlyList<Segment> siblings = SegmentsOn(key, output);

        // Before the run currently in that place; failing that, after the last run on this output;
        // failing that, after the last run on the controller, so the flat list stays grouped.
        int at = index < siblings.Count
            ? Segments.IndexOf(siblings[index])
            : siblings.Count > 0
                ? Segments.IndexOf(siblings[^1]) + 1
                : LastOn(key) + 1;

        Segments.Insert(Math.Clamp(at, 0, Segments.Count), segment);
        Reflow(key);
    }

    private int LastOn(string controllerKey)
    {
        int last = -1;

        for (int i = 0; i < Segments.Count; i++)
        {
            if (KeyEquals(Segments[i].ControllerKey, controllerKey))
            {
                last = i;
            }
        }

        return last;
    }

    /// <summary>By reference: two segments can sit at the same start, and names are not unique.</summary>
    private static int IndexOf(IReadOnlyList<Segment> ordered, Segment segment)
    {
        for (int i = 0; i < ordered.Count; i++)
        {
            if (ReferenceEquals(ordered[i], segment))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Reports what is left to go wrong once the placement is worked out rather than typed.
    /// <para>
    /// Overlaps and gaps are not on the list any more, because <see cref="Reflow"/> makes them
    /// impossible to express: runs on an output are laid end to end in wiring order, and an output
    /// begins where the one before it finishes. Nor is running past the controller's configured LED
    /// count, which was never a limit - that setting is the sum of the runs plugged in, and saving
    /// writes it to agree with them.
    /// </para>
    /// <para>
    /// What is left is a run with no length, a run on no controller, and an output number with
    /// nothing wired to the outputs before it.
    /// </para>
    /// </summary>
    public IReadOnlyList<string> Validate(IReadOnlyDictionary<string, int>? ledCounts = null)
    {
        var problems = new List<string>();

        foreach (Segment orphan in Segments.Where(s => string.IsNullOrWhiteSpace(s.ControllerKey)))
        {
            problems.Add($"'{orphan.Name}' is not assigned to a controller.");
        }

        foreach (string key in ActiveControllerKeys())
        {
            string label = FindController(key)?.DisplayName() ?? key;

            foreach (Segment segment in SegmentsOn(key).Where(s => s.Count <= 0))
            {
                problems.Add($"{label}: '{segment.Name}' has no LEDs.");
            }

            // Outputs are numbered by their place in the controller's own wiring, so output 3 with
            // nothing on outputs 1 and 2 means the numbering has drifted from the hardware.
            IReadOnlyList<(int Number, int Length)> outputs = OutputLengths(key);

            for (int i = 0; i < outputs.Count; i++)
            {
                if (outputs[i].Number != i + 1)
                {
                    problems.Add(
                        $"{label}: there are stretches on output {outputs[i].Number} but nothing on output {i + 1}.");
                }
            }

            // Not a limit being broken - the controller's setting is simply out of date with what
            // is plugged in, and WLED clamps segments to it, so the difference would sit dark.
            // Said here until LedBalloon writes the output lengths back itself.
            int described = outputs.Sum(o => o.Length);

            if (ledCounts is not null && ledCounts.TryGetValue(key, out int configured) &&
                configured > 0 && described > configured)
            {
                problems.Add(
                    $"{label}: the stretches add up to {described} LEDs but the controller is still set up for " +
                    $"{configured}. Lengthen its LED outputs to match, or the last {described - configured} " +
                    "stay dark.");
            }
        }

        return problems;
    }

    /// <summary>
    /// Everything about this house except when it was written, hashed.
    /// <para>
    /// For telling two copies apart when their revisions match, which means either that they are
    /// the same document or that two people edited in a network split and neither knows. The
    /// revision and the timestamp are left out on purpose: they say when, not what.
    /// </para>
    /// </summary>
    public string Fingerprint()
    {
        JsonNode? node = JsonNode.Parse(Encoding.UTF8.GetString(ProjectSerialization.ToUtf8(this)));

        if (node is JsonObject document)
        {
            document.Remove("revision");
            document.Remove("savedUtc");
        }

        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(node?.ToJsonString() ?? string.Empty)))[..16];
    }

    /// <summary>
    /// Reassembles a house from the slices each controller holds. Later slices add to the picture;
    /// none of them overwrites another's runs.
    /// <para>
    /// Only for reading schema 1, where each box held its own runs and the house was what they added
    /// up to. Mirrored copies must not be unioned: a box that was offline while a run was deleted
    /// still holds it, and unioning would bring it back from the dead.
    /// </para>
    /// </summary>
    public static LedBalloonProject Assemble(IEnumerable<LedBalloonProject> slices)
    {
        ArgumentNullException.ThrowIfNull(slices);

        var house = new LedBalloonProject { Name = string.Empty };
        var seenSegments = new HashSet<string>(StringComparer.Ordinal);

        foreach (LedBalloonProject slice in slices)
        {
            if (string.IsNullOrEmpty(house.Name) || house.Name == "My House")
            {
                house.Name = slice.Name;
            }

            house.Revision = Math.Max(house.Revision, slice.Revision);
            house.SavedUtc = slice.SavedUtc > house.SavedUtc ? slice.SavedUtc : house.SavedUtc;
            house.PhotoHash ??= slice.PhotoHash;
            house.PhotoPath ??= slice.PhotoPath;
            house.PhotoOnDevice |= slice.PhotoOnDevice;

            foreach (ControllerRef controller in slice.Controllers)
            {
                if (house.FindController(controller.Key) is null)
                {
                    house.Controllers.Add(controller);
                }
            }

            foreach (Segment segment in slice.Segments.Where(s => seenSegments.Add(s.Id)))
            {
                house.Segments.Add(segment);
            }

            // Named looks and scenes are unioned by id. Schema 1 had neither in practice - the
            // whole-house looks it could store were never reachable from the UI, and all four
            // copies on the hardware carried an empty list - so there is nothing here to lose.
            foreach (Look look in slice.Looks.Where(l => house.FindLook(l.Id) is null))
            {
                house.Looks.Add(look);
            }

            foreach (Scene scene in slice.Scenes.Where(s => house.FindScene(s.Id) is null))
            {
                house.Scenes.Add(scene);
            }
        }

        if (string.IsNullOrWhiteSpace(house.Name))
        {
            house.Name = "My House";
        }

        return house;
    }

    private static bool KeyEquals(string? a, string? b) =>
        string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);
}
