using System.ComponentModel;
using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// Changing a run's length changes its output's length and its controller's total on screen at once.
/// <para>
/// Both are the runs added up, and both are what the next save writes, but they were only worked
/// out when the list was rebuilt - so North Lower 1 said 7 LEDs while "Output 1 · 10 LEDs" and
/// "1 segment(s) · 10 LEDs" sat above it until something else redrew the panel.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class TheOutputCountFollowsTheRunTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-output-count-tests-{Guid.NewGuid():N}.json");

    [Fact]
    public void A_new_length_reaches_the_output_and_the_controller() => ui.Run(async () =>
    {
        using FakeController controller = FakeController.Start("Solid");

        // Loaded off the controller the way startup does it, so the runs are watched and the list
        // is built - adding them to the project by hand does neither.
        var stored = new LedBalloonProject
        {
            Segments =
            [
                new Segment
                {
                    Id = "lower", Name = "North Lower 1", ControllerKey = FakeController.Key,
                    Output = 1, Count = 10,
                },
            ],
        };
        controller.Files["ledballoon.json"] =
            System.Text.Encoding.UTF8.GetBytes(ProjectChanges.Document(stored).ToJsonString());

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        await app.AddDeviceAsync(controller.Host, null);
        await app.LoadProjectCommand.ExecuteAsync(null);

        Segment run = Assert.Single(app.Project.Segments);
        ControllerCoverage card = Assert.Single(app.Coverage, c => c.Outputs.Count > 0);
        OutputGroup output = card.Outputs[0];

        var heard = new List<string>();
        output.PropertyChanged += (_, e) => heard.Add($"output.{e.PropertyName}");
        card.PropertyChanged += (_, e) => heard.Add($"card.{e.PropertyName}");

        run.Count = 7;

        Assert.Equal("7 LEDs", output.Summary);
        Assert.Contains("7 LEDs", card.Summary, StringComparison.Ordinal);

        // Said, not just true: a binding only reads it again when it is told to.
        Assert.Contains("output.Summary", heard);
        Assert.Contains("card.Summary", heard);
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
