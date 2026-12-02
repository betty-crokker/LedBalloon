using LedBalloon.Core.Models;

namespace LedBalloon.Core.Layout;

/// <summary>
/// The house's palettes against the controllers that have to show them.
/// <para>
/// Everything in the layout - scenes, looks, the palette picker - talks about a house palette by its
/// house number, which means the same gradient everywhere. Only at the edge, where something goes to
/// a controller or comes back from one, is that number turned into the controller's own: on the way
/// out the palette is put on the box if it is not there already and its number there is sent; on the
/// way in a controller's number is looked up against what its file holds.
/// </para>
/// </summary>
public static class HousePalettes
{
    /// <summary>
    /// The first house number. Well clear of WLED's own: its built-ins stop in the seventies and its
    /// custom palettes count down from 255, so nothing a controller says can be mistaken for one.
    /// </summary>
    public const int FirstId = 1000;

    /// <summary>True for a house palette's number, which no controller understands as it is.</summary>
    public static bool IsHouse(int? paletteId) => paletteId is >= FirstId;

    /// <summary>True when two gradients are the same colours at the same places.</summary>
    public static bool Same(IReadOnlyList<PaletteStop> a, IReadOnlyList<PaletteStop> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        return a.Count == b.Count &&
               a.OrderBy(s => s.Position).Zip(b.OrderBy(s => s.Position))
                   .All(pair => pair.First.Position == pair.Second.Position &&
                                pair.First.Color.R == pair.Second.Color.R &&
                                pair.First.Color.G == pair.Second.Color.G &&
                                pair.First.Color.B == pair.Second.Color.B);
    }

    /// <summary>The next free house number.</summary>
    public static int NextId(LedBalloonProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.Palettes.Count == 0 ? FirstId : Math.Max(FirstId, project.Palettes.Max(p => p.Id) + 1);
    }

    /// <summary>The house palette with this number, or null.</summary>
    public static HousePalette? Find(LedBalloonProject project, int? id)
    {
        ArgumentNullException.ThrowIfNull(project);
        return id is { } wanted ? project.Palettes.FirstOrDefault(p => p.Id == wanted) : null;
    }

    /// <summary>
    /// The controller's number for a house palette, when it already holds it; null when it does not.
    /// </summary>
    /// <param name="files">The controller's palette files, lowest slot first.</param>
    public static int? OnController(HousePalette palette, IReadOnlyList<byte[]> files)
    {
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(files);

        for (int slot = 0; slot < files.Count; slot++)
        {
            if (palette.IsIn(files[slot]))
            {
                return CustomPaletteCopier.IdForSlot(slot);
            }
        }

        return null;
    }

    /// <summary>
    /// What a controller's own palette number means in this house: the house number for one of its
    /// custom palettes, and the number unchanged for a built-in or one the house does not know.
    /// </summary>
    public static int? ToHouse(LedBalloonProject project, IReadOnlyList<byte[]>? files, int? controllerId)
    {
        ArgumentNullException.ThrowIfNull(project);

        if (controllerId is not { } id || !CustomPaletteCopier.IsCustom(id) || files is null)
        {
            return controllerId;
        }

        int slot = CustomPaletteCopier.SlotForId(id);

        if (slot < 0 || slot >= files.Count)
        {
            return controllerId;
        }

        return project.Palettes.FirstOrDefault(p => p.IsIn(files[slot]))?.Id ?? controllerId;
    }

    /// <summary>Repoints every segment of a state or preset from controller numbers to house numbers.</summary>
    public static void ToHouse(LedBalloonProject project, IReadOnlyList<byte[]>? files, IEnumerable<WledSegment>? segments)
    {
        foreach (WledSegment segment in segments ?? [])
        {
            segment.Palette = ToHouse(project, files, segment.Palette);
        }
    }

    /// <summary>
    /// Takes every custom palette the controllers hold into the house, once each, and repoints the
    /// scenes and looks that used a controller's number at the house number.
    /// <para>
    /// The step from per-controller palettes to house ones. A palette held by two controllers is one
    /// palette; one held by a single controller is named the way the house already called it, or
    /// "Custom 0 (North)" when it never was. Run whenever the files are read: a palette uploaded
    /// through WLED's own editor turns up here the next time, and one already taken in is left alone.
    /// </para>
    /// </summary>
    /// <param name="filesByController">Each controller's palette files, lowest slot first.</param>
    /// <param name="controllerName">What to call a controller in a name made up for a palette.</param>
    /// <returns>True when the layout changed and so needs saving.</returns>
    public static bool Import(
        LedBalloonProject project,
        IReadOnlyDictionary<string, List<byte[]>> filesByController,
        Func<string, string?>? controllerName = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(filesByController);

        bool changed = false;

        foreach ((string key, List<byte[]> files) in filesByController)
        {
            for (int slot = 0; slot < files.Count; slot++)
            {
                IReadOnlyList<PaletteStop> stops = CustomPaletteFile.Parse(files[slot]);

                if (stops.Count < 2 || project.Palettes.Any(p => Same(p.Gradient, stops)))
                {
                    continue;
                }

                // A name the house gave these colours on any controller, not only this one: the same
                // palette copied to a second box was often named there and nowhere else.
                string? given = filesByController
                    .SelectMany(other => other.Value.Select((file, at) => (other.Key, File: file, At: at)))
                    .Where(held => Same(CustomPaletteFile.Parse(held.File), stops))
                    .Select(held => project.NameForPalette(held.Key, CustomPaletteCopier.IdForSlot(held.At)))
                    .FirstOrDefault(name => name is { Length: > 0 });

                string name = given is { Length: > 0 }
                    ? given
                    : controllerName?.Invoke(key) is { Length: > 0 } box
                        ? $"Custom {slot} ({box})"
                        : $"Custom {slot}";

                project.Palettes.Add(new HousePalette
                {
                    Id = NextId(project),
                    Name = UniqueName(project, name),
                    Gradient = stops,
                });

                changed = true;
            }
        }

        changed |= Repoint(project, filesByController);

        // The names live on the palettes themselves now. Kept only while some controller's number
        // still has nothing in the house to go to, which is never once the files have been read.
        if (project.PaletteNames.Count > 0)
        {
            project.PaletteNames.Clear();
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Points scenes and looks still holding a controller's palette number at the house palette it
    /// meant on that controller.
    /// </summary>
    private static bool Repoint(LedBalloonProject project, IReadOnlyDictionary<string, List<byte[]>> filesByController)
    {
        bool changed = false;

        IReadOnlyList<byte[]>? FilesOf(string? key) =>
            key is not null && filesByController.TryGetValue(key, out List<byte[]>? files) ? files : null;

        // Which controller a look's number was read off. A look can be worn on any controller, so
        // the first run wearing one decides; failing that, the first controller holding that slot.
        string? ControllerOfLook(string lookId) =>
            project.Scenes
                .SelectMany(scene => scene.Segments)
                .Where(pair => string.Equals(pair.Value.LookId, lookId, StringComparison.Ordinal))
                .Select(pair => project.FindSegment(pair.Key)?.ControllerKey)
                .FirstOrDefault(key => key is not null);

        foreach (Scene scene in project.Scenes)
        {
            foreach ((string segmentId, SceneEntry entry) in scene.Segments)
            {
                if (entry.LookId is null && CustomPaletteCopier.IsCustom(entry.Palette ?? 0))
                {
                    string? key = project.FindSegment(segmentId)?.ControllerKey;
                    int? house = ToHouse(project, FilesOf(key), entry.Palette);

                    if (house != entry.Palette)
                    {
                        entry.Palette = house;
                        changed = true;
                    }
                }
            }
        }

        foreach (Look look in project.Looks)
        {
            if (!CustomPaletteCopier.IsCustom(look.Palette ?? 0))
            {
                continue;
            }

            string? key = ControllerOfLook(look.Id) ??
                filesByController.Keys.FirstOrDefault(k =>
                    CustomPaletteCopier.SlotForId(look.Palette!.Value) < filesByController[k].Count);

            int? house = ToHouse(project, FilesOf(key), look.Palette);

            if (house != look.Palette)
            {
                look.Palette = house;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>A palette name nothing else in the house is using.</summary>
    public static string UniqueName(LedBalloonProject project, string wanted, int? ignoringId = null)
    {
        ArgumentNullException.ThrowIfNull(project);

        string trimmed = string.IsNullOrWhiteSpace(wanted) ? "Palette" : wanted.Trim();

        bool Taken(string candidate) => project.Palettes.Any(p =>
            p.Id != ignoringId &&
            string.Equals(p.Name.Trim(), candidate, StringComparison.OrdinalIgnoreCase));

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
    /// Makes sure a controller holds a house palette, and says its number there.
    /// </summary>
    /// <param name="files">
    /// The controller's palette files as last read, lowest slot first. Added to when this writes
    /// one, so the next palette put on the same box in the same pass sees it.
    /// </param>
    public static async Task<int> PlaceAsync(
        string host,
        HousePalette palette,
        List<byte[]> files,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(files);

        if (OnController(palette, files) is { } already)
        {
            return already;
        }

        if (files.Count >= CustomPaletteCopier.MaxSlots)
        {
            throw new WledException(
                $"{host} already holds all {CustomPaletteCopier.MaxSlots} custom palettes, so " +
                $"'{palette.Name}' cannot be put on it.");
        }

        // The next slot up, never a gap: WLED stops reading at the first missing file.
        int slot = files.Count;
        byte[] file = palette.File();

        using var to = new WledFileSystemClient(host);
        await to.UploadAsync(CustomPaletteCopier.FileForSlot(slot), file, "application/json", cancellationToken)
            .ConfigureAwait(false);

        files.Add(file);
        return CustomPaletteCopier.IdForSlot(slot);
    }

    /// <summary>
    /// Puts every house palette a state or preset uses onto the controller it is going to, and
    /// repoints its segments at the numbers they have there.
    /// </summary>
    /// <returns>How many palettes had to be written to the controller.</returns>
    public static async Task<int> ToControllerAsync(
        LedBalloonProject project,
        string host,
        List<byte[]> files,
        IEnumerable<WledSegment>? segments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(files);

        int before = files.Count;

        foreach (WledSegment segment in segments ?? [])
        {
            if (!IsHouse(segment.Palette))
            {
                continue;
            }

            segment.Palette = Find(project, segment.Palette) is { } palette
                ? await PlaceAsync(host, palette, files, cancellationToken).ConfigureAwait(false)
                // A number the house has since forgotten. Sending it would mean nothing to the
                // controller, which falls back to its default; saying so is the same result, honestly.
                : 0;
        }

        return files.Count - before;
    }

    /// <summary>
    /// Repoints the segments at a controller's numbers without writing anything, for the palettes
    /// the controller already holds. Returns false when one of them is not on it yet.
    /// </summary>
    public static bool TryToController(
        LedBalloonProject project,
        IReadOnlyList<byte[]> files,
        IEnumerable<WledSegment>? segments)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(files);

        List<WledSegment> touched = [.. (segments ?? []).Where(s => IsHouse(s.Palette))];
        var landed = new Dictionary<WledSegment, int>();

        foreach (WledSegment segment in touched)
        {
            if (Find(project, segment.Palette) is not { } palette)
            {
                landed[segment] = 0;
                continue;
            }

            if (OnController(palette, files) is not { } id)
            {
                return false;
            }

            landed[segment] = id;
        }

        foreach ((WledSegment segment, int id) in landed)
        {
            segment.Palette = id;
        }

        return true;
    }

    /// <summary>
    /// Rewrites a palette in place on a controller that holds an older version of it, so everything
    /// on that box already pointing at its slot shows the new colours.
    /// </summary>
    /// <returns>True when the controller held it and was rewritten.</returns>
    public static async Task<bool> ReplaceAsync(
        string host,
        IReadOnlyList<PaletteStop> was,
        HousePalette now,
        List<byte[]> files,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentNullException.ThrowIfNull(was);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(files);

        int slot = files.FindIndex(file => Same(CustomPaletteFile.Parse(file), was));

        if (slot < 0)
        {
            return false;
        }

        byte[] file = now.File();

        using var to = new WledFileSystemClient(host);
        await to.UploadAsync(CustomPaletteCopier.FileForSlot(slot), file, "application/json", cancellationToken)
            .ConfigureAwait(false);

        files[slot] = file;
        return true;
    }
}
