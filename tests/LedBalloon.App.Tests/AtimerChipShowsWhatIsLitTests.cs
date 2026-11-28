using Avalonia.Media;
using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// The colour chip beside a scene in the timer picker is taken from what the scene actually lights.
/// <para>
/// "Stairs white" is one run of plain white with every other run off, and its chip was a rainbow:
/// the first run with a palette decided it, lit or not, and the white run's palette 0 - "Default",
/// which for Solid means the run's own colour - was looked up as a gradient and came back as WLED's
/// rainbow.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class AtimerChipShowsWhatIsLitTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-chip-tests-{Guid.NewGuid():N}.json");

    [Fact]
    public void A_dark_run_does_not_decide_the_chip() => ui.Run(async () =>
    {
        using FakeController controller = FakeController.Start("Solid");
        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porch", ControllerKey = FakeController.Key, Output = 1, Count = 5,
        });
        app.Project.Segments.Add(new Segment
        {
            Id = "stairs", Name = "Stairs", ControllerKey = FakeController.Key, Output = 1, Count = 5,
        });

        var scene = new Scene { Name = "Stairs white", UnlistedSegmentsOff = false };

        // Off, but still holding a palette the controller can resolve - and listed first.
        scene.Segments["porch"] = new SceneEntry { On = false, Palette = 3, Effect = 0 };
        scene.Segments["stairs"] = new SceneEntry
        {
            On = true, Effect = 0, Palette = 0, Primary = new RgbColor(255, 254, 254),
        };
        app.Project.Scenes.Add(scene);

        await app.AddDeviceAsync(controller.Host, null);
        await app.LoadPalettesAsync();

        app.AddScheduleEntryCommand.Execute(null);

        PresetChoice offered = Assert.Single(
            app.Schedule[^1].Presets, choice => choice.Name.Contains("Stairs white", StringComparison.Ordinal));

        SolidColorBrush chip = Assert.IsType<SolidColorBrush>(offered.Swatch);
        Assert.Equal(Color.FromRgb(255, 254, 254), chip.Color);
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
