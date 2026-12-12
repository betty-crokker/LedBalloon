using Avalonia.Media;
using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// A colour picked for a scene while the house is not following along stays picked.
/// </summary>
[Collection(UiThreadCollection.Name)]
public class TheGlitterColorSticksTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-glitter-{Guid.NewGuid():N}.json");

    private readonly List<FakeController> _open = [];

    [Fact]
    public void The_glitter_color_is_kept_by_the_scene() => ui.Run(async () =>
    {
        MainViewModel app = await GlitterSceneAsync();

        SegmentColorSlot glitter = app.SegmentColors.Single(slot => slot.Label == "Glitter color");
        Assert.Equal(2, glitter.Index);

        glitter.Picked = Colors.Red;
        await Task.Delay(200);

        // Looked away and back, so the boxes are filled again from what the scene now says.
        Segment porch = app.SelectedSegment!;
        app.SelectedSegment = null;
        app.SelectedSegment = porch;

        Assert.Equal(Colors.Red, app.SegmentColors.Single(slot => slot.Index == 2).Picked);
    });

    [Fact]
    public void Picking_the_third_color_leaves_the_first_two_alone() => ui.Run(async () =>
    {
        MainViewModel app = await GlitterSceneAsync();
        Scene scene = app.SelectedScene!.Scene!;
        SceneEntry entry = scene.Segments["porch"];
        entry.Primary = new RgbColor(0, 0, 255);
        entry.Secondary = new RgbColor(0, 255, 0);

        app.SegmentColors.Single(slot => slot.Index == 2).Picked = Colors.Red;

        Assert.Equal(new RgbColor(0, 0, 255), entry.Primary);
        Assert.Equal(new RgbColor(0, 255, 0), entry.Secondary);
        Assert.Equal(new RgbColor(255, 0, 0), entry.Tertiary);
    });

    [Fact]
    public void Overlay_is_kept_by_the_scene() => ui.Run(async () =>
    {
        MainViewModel app = await GlitterSceneAsync();

        SegmentSwitch overlay = app.SegmentSwitches.Single(box => box.Label == "Overlay");
        overlay.On = !overlay.On;
        bool ticked = overlay.On;

        Assert.Equal(ticked, app.SelectedScene!.Scene!.Segments["porch"].Check2);
    });

    [Fact]
    public void Glitter_says_black_means_white() => ui.Run(async () =>
    {
        MainViewModel app = await GlitterSceneAsync();

        Assert.Contains("black glitter color means white", app.SegmentBackgroundNote, StringComparison.Ordinal);

        app.SegmentEffectChoice = app.SegmentEffects.Single(option => option.Id == 0);

        Assert.Empty(app.SegmentBackgroundNote);
    });

    [Fact]
    public void Overlay_says_what_it_does() => ui.Run(async () =>
    {
        MainViewModel app = await GlitterSceneAsync();

        SegmentSwitch overlay = app.SegmentSwitches.Single(box => box.Label == "Overlay");

        Assert.True(overlay.HasHint);
        Assert.Contains("palette is not drawn", overlay.Hint, StringComparison.Ordinal);
    });

    [Fact]
    public void Cool_says_what_it_does() =>
        Assert.Contains("redder as it fades", SegmentSwitch.HintFor("Twinklecat", "Cool"), StringComparison.Ordinal);

    [Fact]
    public void The_twinkle_background_note_shows_beside_a_lone_background_box() => ui.Run(async () =>
    {
        MainViewModel app = await GlitterSceneAsync();

        // Twinklecat on a real palette: the effect reads the background slot and nothing else.
        app.SegmentEffectChoice = app.SegmentEffects.Single(option => option.Id == 2);
        app.SegmentPaletteChoice = app.SegmentPalettes.First(option => option.Id > 5);

        Assert.Equal([1], app.SegmentColors.Select(slot => slot.Index));
        Assert.Contains("background very dimly", app.SegmentBackgroundNote, StringComparison.Ordinal);
    });

    [Fact]
    public void Cancelling_after_ticking_and_unticking_leaves_nothing_to_save() => ui.Run(async () =>
    {
        MainViewModel app = await GlitterSceneAsync();
        await app.SaveProjectCommand.ExecuteAsync(null);
        Assert.False(app.HasUnsavedChanges);

        Segment porch = app.Project.Segments.Single();
        app.SelectedSegment = null;

        app.ShowSegmentEditor = () =>
        {
            SegmentSwitch overlay = app.SegmentSwitches.Single(box => box.Label == "Overlay");
            overlay.On = !overlay.On;
            overlay.On = !overlay.On;
            return Task.FromResult(false);
        };

        await app.PickSegmentAsync(porch);

        app.RefreshUnsavedSummary();
        Assert.False(app.HasUnsavedChanges, app.UnsavedSummary);
        Assert.False(app.SceneEdited);
    });

    [Fact]
    public void Cancelling_puts_a_tick_box_back() => ui.Run(async () =>
    {
        MainViewModel app = await GlitterSceneAsync();
        SceneEntry entry = app.SelectedScene!.Scene!.Segments["porch"];
        bool? before = entry.Check2;

        Segment porch = app.Project.Segments.Single();
        app.SelectedSegment = null;

        app.ShowSegmentEditor = () =>
        {
            SegmentSwitch overlay = app.SegmentSwitches.Single(box => box.Label == "Overlay");
            overlay.On = !overlay.On;
            return Task.FromResult(false);
        };

        await app.PickSegmentAsync(porch);

        Assert.Equal(before, app.SelectedScene!.Scene!.Segments["porch"].Check2);
    });

    private async Task<MainViewModel> GlitterSceneAsync()
    {
        FakeController controller = FakeController.Start(
            ["Solid", "Glitter", "Twinklecat"],
            ["", "Glitter@!,!,,,,,Overlay;,,Glitter color;!;;pal=0,m12=0", "Twinklecat@!,Twinkle rate,,,,Cool;!,!;!"],
            null, FakeController.Key, on: true);
        _open.Add(controller);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));
        app.LiveSync = false;

        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porchline", ControllerKey = FakeController.Key,
            Output = 1, Count = 10, SegmentId = 0,
        });

        await app.AddDeviceAsync(controller.Host, null);
        await app.LoadPalettesAsync();
        app.ReadTheHouseAtStartup();

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Christmas"));
        await app.NewSceneCommand.ExecuteAsync(null);

        app.SelectedSegment = app.Project.Segments.Single();
        app.SegmentEffectChoice = app.SegmentEffects.Single(option => option.Id == 1);

        return app;
    }

    public void Dispose()
    {
        foreach (FakeController controller in _open)
        {
            controller.Dispose();
        }

        File.Delete(_preferences);
        GC.SuppressFinalize(this);
    }
}
