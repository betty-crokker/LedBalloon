using System.Text;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// The house's palettes against the controllers' own numbers for them.
/// <para>
/// A controller knows a custom palette only by its slot, counted down from 255, so the same number
/// was a different gradient on each box. The house keeps them under numbers of its own and turns
/// them into a controller's only on the way to it, and back on the way from it.
/// </para>
/// </summary>
public class HousePalettesTests
{
    private const string North = "20e7c86a1be8";
    private const string South = "40915102b7a4";

    private static byte[] File(string text) => Encoding.UTF8.GetBytes(text);

    private static readonly byte[] Fireworks = File("""{"palette":[0,"000000",37,"ffffff",116,"ff00ff",255,"ff0000"]}""");
    private static readonly byte[] Icicles = File("""{"palette":[0,"000000",1,"0000ff",129,"ffffff",255,"870000"]}""");

    /// <summary>Icicles as WLED's own editor writes it: the same colours, spelled as numbers.</summary>
    private static readonly byte[] IciclesAsNumbers = File("""{"palette":[0,0,0,0,1,0,0,255,129,255,255,255,255,135,0,0]}""");

    private static Dictionary<string, List<byte[]>> Held(params (string Key, byte[][] Files)[] boxes) =>
        boxes.ToDictionary(b => b.Key, b => b.Files.ToList(), StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void A_palette_on_two_controllers_is_one_palette_whatever_the_spelling()
    {
        var project = new LedBalloonProject();

        bool changed = HousePalettes.Import(project, Held((North, [Fireworks, Icicles]), (South, [IciclesAsNumbers])));

        Assert.True(changed);
        Assert.Equal(2, project.Palettes.Count);
        Assert.Equal([HousePalettes.FirstId, HousePalettes.FirstId + 1], project.Palettes.Select(p => p.Id));
    }

    [Fact]
    public void Taking_them_in_twice_changes_nothing_the_second_time()
    {
        var project = new LedBalloonProject();
        Dictionary<string, List<byte[]>> held = Held((North, [Fireworks]));

        HousePalettes.Import(project, held);

        Assert.False(HousePalettes.Import(project, held));
        Assert.Single(project.Palettes);
    }

    [Fact]
    public void A_name_the_house_gave_it_is_kept_and_an_unnamed_one_says_where_it_came_from()
    {
        var project = new LedBalloonProject();
        project.NamePalette(North, 254, "Icicles");

        HousePalettes.Import(project, Held((North, [Fireworks, Icicles])), key => key == North ? "North" : null);

        Assert.Equal(["Custom 0 (North)", "Icicles"], project.Palettes.Select(p => p.Name));

        // The names live on the palettes now.
        Assert.Empty(project.PaletteNames);
    }

    [Fact]
    public void A_name_given_on_any_controller_holding_the_colours_is_used()
    {
        var project = new LedBalloonProject();

        // Named on South, where it was copied to, and not on North, where it was made.
        project.NamePalette(South, 255, "Icicles");

        HousePalettes.Import(project, Held((North, [Fireworks, Icicles]), (South, [Icicles])), _ => "Box");

        Assert.Contains(project.Palettes, p => p.Name == "Icicles" && p.IsIn(Icicles));
    }

    [Fact]
    public void A_look_is_repointed_through_the_controller_of_a_run_wearing_it()
    {
        var project = new LedBalloonProject();
        project.Segments.Add(new Segment { Id = "roof", ControllerKey = South, Output = 1, Count = 10 });

        var look = new Look { Id = "ice", Name = "Ice", Palette = 255 };
        project.Looks.Add(look);

        var scene = new Scene { Name = "Winter" };
        scene.Wear("roof", "ice");
        project.Scenes.Add(scene);

        // 255 is Fireworks on North and Icicles on South; the look is worn on South.
        HousePalettes.Import(project, Held((North, [Fireworks]), (South, [Icicles])));

        HousePalette icicles = project.Palettes.Single(p => p.IsIn(Icicles));
        Assert.Equal(icicles.Id, look.Palette);
    }

    [Fact]
    public void A_built_in_number_is_left_alone_both_ways()
    {
        var project = new LedBalloonProject();
        HousePalettes.Import(project, Held((North, [Fireworks])));

        Assert.Equal(36, HousePalettes.ToHouse(project, [Fireworks], 36));

        var segment = new WledSegment { Palette = 36 };
        Assert.True(HousePalettes.TryToController(project, [Fireworks], [segment]));
        Assert.Equal(36, segment.Palette);
    }

    [Fact]
    public void On_the_way_out_it_becomes_the_number_it_has_on_that_controller()
    {
        var project = new LedBalloonProject();
        HousePalettes.Import(project, Held((North, [Fireworks, Icicles])));

        int icicles = project.Palettes.Single(p => p.IsIn(Icicles)).Id;

        var onNorth = new WledSegment { Palette = icicles };
        var onSouth = new WledSegment { Palette = icicles };

        Assert.True(HousePalettes.TryToController(project, [Fireworks, Icicles], [onNorth]));
        Assert.True(HousePalettes.TryToController(project, [IciclesAsNumbers], [onSouth]));

        Assert.Equal(254, onNorth.Palette);
        Assert.Equal(255, onSouth.Palette);
    }

    [Fact]
    public void And_says_so_when_the_controller_does_not_hold_it_yet()
    {
        var project = new LedBalloonProject();
        HousePalettes.Import(project, Held((North, [Fireworks])));

        var segment = new WledSegment { Palette = HousePalettes.FirstId };

        Assert.False(HousePalettes.TryToController(project, [Icicles], [segment]));

        // Untouched, so the caller can put the palette there and try again.
        Assert.Equal(HousePalettes.FirstId, segment.Palette);
    }

    [Fact]
    public void On_the_way_in_a_controller_number_becomes_the_house_one()
    {
        var project = new LedBalloonProject();
        HousePalettes.Import(project, Held((North, [Fireworks, Icicles])));

        int icicles = project.Palettes.Single(p => p.IsIn(Icicles)).Id;

        Assert.Equal(icicles, HousePalettes.ToHouse(project, [Fireworks, Icicles], 254));
        Assert.Equal(icicles, HousePalettes.ToHouse(project, [IciclesAsNumbers], 255));
    }

    [Fact]
    public void The_house_palettes_are_kept_in_the_layout_file()
    {
        var project = new LedBalloonProject();
        HousePalettes.Import(project, Held((North, [Fireworks])));
        project.Palettes[0].Name = "Fireworks";

        JsonRoundTrip(project, out LedBalloonProject back);

        HousePalette kept = Assert.Single(back.Palettes);
        Assert.Equal("Fireworks", kept.Name);
        Assert.True(kept.IsIn(Fireworks));
        Assert.Equal(LedBalloonProject.CurrentSchema, back.Schema);
    }

    private static void JsonRoundTrip(LedBalloonProject project, out LedBalloonProject back)
    {
        System.Text.Json.Nodes.JsonObject document = ProjectChanges.Document(project);
        back = System.Text.Json.JsonSerializer.Deserialize<LedBalloonProject>(document.ToJsonString())!;
    }
}
