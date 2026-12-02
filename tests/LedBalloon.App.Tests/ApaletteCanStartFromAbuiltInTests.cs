using LedBalloon.App.ViewModels;
using LedBalloon.Core;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// A new palette can begin as a copy of a built-in one.
/// <para>
/// The built-ins are firmware and cannot be changed, and a new palette always began as red to blue -
/// so "Icefire, but a little different" meant rebuilding Icefire by hand, one colour at a time.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ApaletteCanStartFromAbuiltInTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-starter-tests-{Guid.NewGuid():N}.json");

    /// <summary>Icefire as North Lower's /json/palx reports it.</summary>
    private static readonly PaletteStop[] Icefire =
    [
        new(0, new RgbColor(0, 0, 0)),
        new(59, new RgbColor(0, 9, 45)),
        new(119, new RgbColor(0, 38, 255)),
        new(149, new RgbColor(3, 100, 255)),
        new(180, new RgbColor(23, 199, 255)),
        new(217, new RgbColor(100, 235, 255)),
        new(255, new RgbColor(255, 255, 255)),
    ];

    [Fact]
    public void The_gradients_are_offered_and_the_recipes_are_not() => ui.Run(async () =>
    {
        using FakeController controller = FakeController.Start("Solid");
        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        await app.AddDeviceAsync(controller.Host, null);
        DeviceViewModel device = Assert.Single(app.Devices);

        // The fake's names are Default, * Random Cycle, * Color 1, * Colors 1&2, * Color Gradient,
        // * Colors Only, Ocean, Analogous. Ocean is given Icefire's colours here; Analogous has none.
        app.Palettes = new Dictionary<string, IReadOnlyDictionary<int, WledPalette>>
        {
            [device.DeviceKey!] = new Dictionary<int, WledPalette>
            {
                [0] = new() { Stops = Icefire },
                [3] = new() { Placeholders = ["c1", "c1", "c2", "c2"] },
                [6] = new() { Stops = Icefire },
                [255] = new() { Stops = Icefire },
            },
        };

        PaletteStarter offered = Assert.Single(app.BuiltInPalettesFor(device));

        Assert.Equal("Ocean", offered.Name);
        Assert.Equal(Icefire, offered.Stops);
    });

    [Fact]
    public void Starting_from_one_makes_a_new_palette_with_its_colours() => ui.Run(async () =>
    {
        using FakeController controller = FakeController.Start("Solid");
        await using var device = new DeviceViewModel(controller.Host);
        await device.ConnectAsync();

        var editor = new PaletteEditorViewModel(
            new LedBalloonProject(), device, builtIns: [new PaletteStarter("Icefire", Icefire)]);

        await editor.LoadAsync();
        editor.StartFromCommand.Execute(editor.BuiltIns[0]);

        PaletteChoice made = Assert.Single(editor.Palettes);
        Assert.Same(made, editor.Chosen);
        Assert.Equal("Icefire copy", editor.Name);
        Assert.Equal(Icefire, editor.Edited.Stops);

        // And it is the controller's own now: saving writes it as the first custom palette.
        Assert.True(await editor.SaveAsync());
        Assert.Equal(Icefire, CustomPaletteFile.Parse(controller.Files["palette0.json"]));
    });

    public void Dispose()
    {
        GC.SuppressFinalize(this);

        if (File.Exists(_preferences))
        {
            File.Delete(_preferences);
        }
    }
}
