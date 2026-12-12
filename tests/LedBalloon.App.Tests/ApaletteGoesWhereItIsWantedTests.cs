using LedBalloon.App.ViewModels;
using LedBalloon.Core;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// The house's palettes: taken in from the controllers once, the same on every controller, and put
/// on a controller the moment something there uses one.
/// <para>
/// WLED keeps a custom palette as a file on one box and knows it only by its slot, counted down from
/// 255 - so "254" was a different gradient on every controller, a scene saying 254 meant whatever
/// the box it landed on held, and a palette made on North had to be copied to South by hand before
/// South could show it. A segment asking for a palette its controller does not hold falls silently
/// back to palette 0, with nothing said.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ApaletteGoesWhereItIsWantedTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-carry-tests-{Guid.NewGuid():N}.json");

    private const string North = "aa:bb:cc:dd:ee:ff";
    private const string South = "11:22:33:44:55:66";

    /// <summary>North's two, in its own slot order. The second is the one South also has.</summary>
    private const string Fireworks = """{"palette":[0,"000000",37,"ffffff",116,"ff00ff",255,"ff0000"]}""";
    private const string Icicles = """{"palette":[0,"000000",1,"0000ff",129,"ffffff",255,"870000"]}""";

    [Fact]
    public void Each_palette_the_controllers_hold_is_taken_in_once() => ui.Run(async () =>
    {
        (MainViewModel app, _, _) = await HouseAsync(named: true);

        // Icicles is on both boxes, under a different number on each; it is one palette.
        Assert.Equal(2, app.Project.Palettes.Count);
        Assert.Contains(app.Project.Palettes, p => p.Name == "Fireworks");
        Assert.All(app.Project.Palettes, p => Assert.True(HousePalettes.IsHouse(p.Id)));

        // Taking them in is a change to the layout, which has to be saved to reach every controller.
        Assert.True(app.HasUnsavedChanges);
    });

    [Fact]
    public void Every_controller_is_offered_the_same_ones() => ui.Run(async () =>
    {
        (MainViewModel app, _, _) = await HouseAsync();

        int[] HouseRows() =>
            [.. app.SegmentPalettes.Where(o => HousePalettes.IsHouse(o.Id)).Select(o => o.Id)];

        app.SelectedSegment = app.Project.Segments.Single(s => s.ControllerKey == North);
        int[] onNorth = HouseRows();

        app.SelectedSegment = app.Project.Segments.Single(s => s.ControllerKey == South);
        int[] onSouth = HouseRows();

        Assert.Equal(2, onNorth.Length);
        Assert.Equal(onNorth, onSouth);
    });

    [Fact]
    public void A_scene_that_named_a_controller_number_names_the_house_palette() => ui.Run(async () =>
    {
        (MainViewModel app, _, _) = await HouseAsync(beforeLoading: app =>
        {
            // 255 on North is Fireworks; 255 on South is Icicles. The same number, two palettes.
            var scene = new Scene { Name = "Fall", UnlistedSegmentsOff = false };
            scene.Segments["porch"] = new SceneEntry { Effect = 1, Palette = 255 };
            scene.Segments["roof"] = new SceneEntry { Effect = 1, Palette = 255 };
            app.Project.Scenes.Add(scene);
        });

        Scene fall = Assert.Single(app.Project.Scenes);
        int fireworks = app.Project.Palettes.Single(p => p.IsIn(System.Text.Encoding.UTF8.GetBytes(Fireworks))).Id;
        int icicles = app.Project.Palettes.Single(p => p.IsIn(System.Text.Encoding.UTF8.GetBytes(Icicles))).Id;

        Assert.Equal(fireworks, fall.Segments["porch"].Palette);
        Assert.Equal(icicles, fall.Segments["roof"].Palette);
    });

    [Fact]
    public void Picking_one_this_controller_lacks_puts_it_there_and_sends_its_number_there() => ui.Run(async () =>
    {
        (MainViewModel app, _, FakeController south) = await HouseAsync();

        int fireworks = app.Project.Palettes.Single(p => p.IsIn(System.Text.Encoding.UTF8.GetBytes(Fireworks))).Id;

        app.MasterOn = true;
        app.SelectedSegment = app.Project.Segments.Single(s => s.ControllerKey == South);
        app.SegmentPaletteChoice = app.SegmentPalettes.Single(o => o.Id == fireworks);

        // South held one already, so this is its second: slot 1, which answers to 254 there.
        for (int tries = 0; tries < 60 && !south.Files.ContainsKey("palette1.json"); tries++)
        {
            await Task.Delay(50);
        }

        Assert.Equal(Fireworks.Replace(" ", string.Empty, StringComparison.Ordinal),
            System.Text.Encoding.UTF8.GetString(south.Files["palette1.json"]));

        // Through the handler that makes the controller notice: /edit writes the file and stops
        // there, and the segment falls back to palette 0 with nothing said. Measured on 0.15.3.
        Assert.Contains("upload", south.Uploads);

        Assert.True(await WaitFor(() => south.Posts.Any(p => p.Contains("\"pal\":254", StringComparison.Ordinal))),
            string.Join(" | ", south.Posts));

        // And never the house number, which means nothing to a controller.
        Assert.DoesNotContain(south.Posts, p => p.Contains($"\"pal\":{fireworks}", StringComparison.Ordinal));

        // While the picker goes on saying which of the house's palettes it is.
        Assert.Equal(fireworks, app.SegmentPaletteChoice?.Id);
    });

    private static async Task<bool> WaitFor(Func<bool> condition)
    {
        for (int tries = 0; tries < 60; tries++)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50);
        }

        return condition();
    }

    private async Task<(MainViewModel App, FakeController North, FakeController South)> HouseAsync(
        bool named = false,
        Action<MainViewModel>? beforeLoading = null)
    {
        FakeController north = FakeController.Start(["Solid"], null, null, North);
        FakeController south = FakeController.Start(["Solid"], null, null, South);

        north.Holds(Fireworks, Icicles);
        south.Holds(Icicles);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        // These are about what reaches the controllers, so the lights have to follow along.
        app.LiveSync = true;

        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porchline", ControllerKey = North,
            Output = 1, Count = 5, SegmentId = 0,
        });

        app.Project.Segments.Add(new Segment
        {
            Id = "roof", Name = "Roofline", ControllerKey = South,
            Output = 1, Count = 5, SegmentId = 0,
        });

        if (named)
        {
            // What the house called it back when names were kept per controller.
            app.Project.NamePalette(North, 255, "Fireworks");
        }

        beforeLoading?.Invoke(app);

        await app.AddDeviceAsync(north.Host, null);
        await app.AddDeviceAsync(south.Host, null);

        await app.LoadPalettesAsync();

        _open.Add(north);
        _open.Add(south);

        return (app, north, south);
    }

    private readonly List<FakeController> _open = [];

    public void Dispose()
    {
        GC.SuppressFinalize(this);

        foreach (FakeController controller in _open)
        {
            controller.Dispose();
        }

        if (File.Exists(_preferences))
        {
            File.Delete(_preferences);
        }
    }
}
