using LedBalloon.App.ViewModels;
using LedBalloon.Core;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// A palette can be made to end where it starts, and the palette a segment wears can be edited from
/// the segment.
/// <para>
/// Colorloop walks through a palette and starts again, and WLED blends the last colour back to the
/// first over the final sixteenth of the walk - so Icicles went white and then blue again in an
/// instant. Mirroring it, blue to white and back, takes the edge away. And the pencil beside the
/// palette picker had gone from every house palette, so there was no way to try.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ApaletteCanGoThereAndBackTests(UiThreadFixture ui)
{
    private static readonly PaletteStop[] Icicles =
    [
        new(0, new RgbColor(0, 38, 255)),
        new(55, new RgbColor(3, 100, 255)),
        new(118, new RgbColor(23, 199, 255)),
        new(181, new RgbColor(100, 235, 255)),
        new(255, new RgbColor(255, 255, 255)),
    ];

    private static LedBalloonProject House()
    {
        var project = new LedBalloonProject();
        project.Palettes.Add(new HousePalette { Id = 1000, Name = "Fireworks", Gradient = [new(0, default), new(255, new RgbColor(255, 0, 0))] });
        project.Palettes.Add(new HousePalette { Id = 1001, Name = "Icicles", Gradient = Icicles });
        return project;
    }

    [Fact]
    public void Icicles_goes_blue_to_white_and_back_to_blue() => ui.Run(async () =>
    {
        var editor = new PaletteEditorViewModel(House()) { OpenOn = 1001 };
        await editor.LoadAsync();

        Assert.Equal("Icicles", editor.Name);

        editor.MakeItLoopCommand.Execute(null);

        IReadOnlyList<PaletteStop> looped = editor.Edited.Stops;

        Assert.Equal(9, looped.Count);
        Assert.Equal(0, looped[0].Position);
        Assert.Equal(255, looped[^1].Position);

        // Ends where it starts, turns at white in the middle.
        Assert.Equal(looped[0].Color, looped[^1].Color);
        Assert.Equal(new RgbColor(255, 255, 255), looped[4].Color);
        Assert.Equal(128, looped[4].Position);

        // In order, so the rows read as the gradient does.
        Assert.Equal(looped.OrderBy(s => s.Position).Select(s => s.Position), looped.Select(s => s.Position));
    });

    [Fact]
    public void A_house_palette_on_a_segment_can_be_edited_from_it() => ui.Run(() =>
    {
        string preferences = Path.Combine(Path.GetTempPath(), $"ledballoon-loop-{Guid.NewGuid():N}.json");
        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(preferences));

        app.Project.Palettes.Add(new HousePalette { Id = 1001, Name = "Icicles", Gradient = Icicles });
        app.SegmentPalettes.Add(new PaletteOption(1001, "Icicles", null));
        app.SegmentPaletteChoice = app.SegmentPalettes[0];

        Assert.True(app.SegmentPaletteIsCustom);
        return Task.CompletedTask;
    });
}
