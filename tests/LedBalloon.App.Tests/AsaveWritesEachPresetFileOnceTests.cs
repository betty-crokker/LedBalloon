using System.Text;
using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// A save reads each controller's preset file once and writes it back once, however many scenes it
/// publishes, and does the controllers side by side.
/// <para>
/// Every scene used to read the file afresh and write it back with a backup of its own - ten scenes
/// on three controllers was thirty reads and up to thirty writes and backups, each waiting for the
/// one before, at a tenth of a second or more apiece.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class AsaveWritesEachPresetFileOnceTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-preset-once-{Guid.NewGuid():N}.json");

    private const string North = "aa:bb:cc:dd:ee:ff";
    private const string South = "11:22:33:44:55:66";

    [Fact]
    public void Three_new_scenes_are_one_write_of_the_file_on_each_controller() => ui.Run(async () =>
    {
        using FakeController north = FakeController.Start(["Solid", "Blink"], null, null, North);
        using FakeController south = FakeController.Start(["Solid", "Blink"], null, null, South);

        foreach (FakeController controller in new[] { north, south })
        {
            controller.Files["presets.json"] = Encoding.UTF8.GetBytes("""{ "0": {} }""");
        }

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porch", ControllerKey = North, Output = 1, Count = 5, SegmentId = 0,
        });

        app.Project.Segments.Add(new Segment
        {
            Id = "roof", Name = "Roof", ControllerKey = South, Output = 1, Count = 5, SegmentId = 0,
        });

        foreach (string name in new[] { "Red", "Green", "Blue" })
        {
            var scene = new Scene { Name = name };
            scene.Segments["porch"] = new SceneEntry { Effect = 1 };
            scene.Segments["roof"] = new SceneEntry { Effect = 1 };
            app.Project.Scenes.Add(scene);
        }

        await app.AddDeviceAsync(north.Host, null);
        await app.AddDeviceAsync(south.Host, null);

        app.HasUnsavedChanges = true;
        await app.SaveProjectCommand.ExecuteAsync(null);

        foreach (FakeController controller in new[] { north, south })
        {
            Assert.Equal(1, controller.Written.Count(name => name == "presets.json"));
            Assert.Equal(1, controller.Written.Count(name => name == "presets.bak.json"));

            string held = Encoding.UTF8.GetString(controller.Files["presets.json"]);
            Assert.Contains("\"Red\"", held, StringComparison.Ordinal);
            Assert.Contains("\"Green\"", held, StringComparison.Ordinal);
            Assert.Contains("\"Blue\"", held, StringComparison.Ordinal);
        }

        // And a second save with nothing changed writes none.
        int before = north.Written.Count(name => name == "presets.json");
        await app.SaveProjectCommand.ExecuteAsync(null);
        Assert.Equal(before, north.Written.Count(name => name == "presets.json"));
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
