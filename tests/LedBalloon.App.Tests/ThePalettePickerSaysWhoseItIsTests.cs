using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// The palette list keeps a controller's own palettes together, by their names, and says which
/// controller any other palette is on.
/// <para>
/// North's own "Custom 0" and "Custom 1" were filed among the C's, and South's "Custom 0" sat at the
/// foot of the list under the same words - one palette shown twice and the other one missing, as far
/// as anybody looking could tell. And "Make a new palette" stayed picked after the editor closed, so
/// choosing it a second time did nothing.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ThePalettePickerSaysWhoseItIsTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-picker-tests-{Guid.NewGuid():N}.json");

    private const string Blue = """{"palette":[0,"0026ff",255,"ffffff"]}""";
    private const string Red = """{"palette":[0,"000000",255,"ff0000"]}""";
    private const string Green = """{"palette":[0,"000000",255,"00ff00"]}""";

    [Fact]
    public void The_house_palettes_come_after_the_built_ins_by_their_names() => ui.Run(async () =>
    {
        using FakeController north = FakeController.Start(["Solid"], null, null, "20e7c86a1be8");
        using FakeController south = FakeController.Start(["Solid"], null, null, "40915102b7a4");

        north.Holds(Blue, Red);
        south.Holds(Green);

        MainViewModel app = await OpenOnNorthAsync(north, south);

        // Blue was North's second file. Named in the house, it is called that on every controller.
        HousePalette blue = app.Project.Palettes.Single(p => p.IsIn(System.Text.Encoding.UTF8.GetBytes(Blue)));
        blue.Name = "Icefire copy";
        app.SelectedSegment = null;
        app.SelectedSegment = app.Project.Segments[0];

        string[] names = [.. app.SegmentPalettes
            .Where(o => o.Kind != PaletteKind.Rule)
            .Select(o => o.Name)];

        int ocean = Array.IndexOf(names, "Ocean");
        int first = Array.FindIndex(names, n => HousePalettes.IsHouse(
            app.SegmentPalettes.First(o => o.Name == n).Id));

        // All three of the house's - South's green as well as North's two - together, after the
        // built-ins, and then the invitation to make another.
        Assert.True(ocean >= 0 && first > ocean, string.Join(" | ", names));
        Assert.Equal(3, names.Skip(first).Take(names.Length - 1 - first).Count());
        Assert.Contains("Icefire copy", names.Skip(first));
        Assert.Equal("Make a new palette...", names[^1]);
    });

    [Fact]
    public void Make_a_new_palette_can_be_chosen_again() => ui.Run(async () =>
    {
        using FakeController north = FakeController.Start(["Solid"], null, null, "20e7c86a1be8");
        using FakeController south = FakeController.Start(["Solid"], null, null, "40915102b7a4");

        MainViewModel app = await OpenOnNorthAsync(north, south);

        int opened = 0;
        app.ShowPaletteEditor = _ =>
        {
            opened++;
            return Task.FromResult(false);
        };

        for (int time = 1; time <= 2; time++)
        {
            app.SegmentPaletteChoice = app.SegmentPalettes.Single(o => o.Kind == PaletteKind.Create);

            // The editor is opened from a posted callback, and the list refilled after it closes.
            for (int wait = 0; wait < 100 && (opened < time || app.IsBusy); wait++)
            {
                await Task.Delay(20);
            }

            await Task.Delay(100);

            Assert.Equal(time, opened);
            Assert.NotEqual(PaletteKind.Create, app.SegmentPaletteChoice?.Kind);
        }
    });

    private async Task<MainViewModel> OpenOnNorthAsync(FakeController north, FakeController south)
    {
        var stored = new LedBalloonProject
        {
            Segments =
            [
                new Segment
                {
                    Id = "roof", Name = "North roof", ControllerKey = "20e7c86a1be8",
                    Output = 1, Count = 10,
                },
                new Segment
                {
                    Id = "porch", Name = "South porch", ControllerKey = "40915102b7a4",
                    Output = 1, Count = 10,
                },
            ],
        };

        north.Files["ledballoon.json"] =
            System.Text.Encoding.UTF8.GetBytes(ProjectChanges.Document(stored).ToJsonString());

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        await app.AddDeviceAsync(north.Host, null);
        await app.AddDeviceAsync(south.Host, null);
        await app.LoadProjectCommand.ExecuteAsync(null);
        await app.LoadPalettesAsync();

        app.SelectedSegment = app.Project.Segments.Single(s => s.Id == "roof");
        return app;
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);

        if (File.Exists(_preferences))
        {
            File.Delete(_preferences);
        }
    }
}
