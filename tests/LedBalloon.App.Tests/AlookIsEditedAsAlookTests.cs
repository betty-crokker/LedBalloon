using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// The stretch editor edits one of two things, chosen at its top: this stretch's own settings, or
/// a named look that other stretches and scenes wear as well.
/// </summary>
[Collection(UiThreadCollection.Name)]
public class AlookIsEditedAsAlookTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-look-{Guid.NewGuid():N}.json");

    private readonly List<FakeController> _open = [];

    [Fact]
    public void A_stretch_starts_with_settings_of_its_own() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();

        Assert.True(app.EditsOwnSettings);
        Assert.False(app.EditsNamedLook);
        Assert.Equal("Changes here affect only this stretch, in this scene.", app.EditReach);
    });

    /// <summary>It said every other stretch would follow, and quietly stopped using the look instead.</summary>
    [Fact]
    public void Changing_a_look_changes_it_everywhere_it_is_worn() => ui.Run(async () =>
    {
        MainViewModel app = await WithAlookOnBothAsync();

        app.SegmentEffectChoice = app.SegmentEffects.Single(effect => effect.Name == "Blink");
        app.SegmentSpeed = 33;

        Look look = app.Project.Looks.Single();
        Assert.Equal((1, (byte?)33), (look.Effect!.Value, look.Speed));
        Assert.All(app.SelectedScene!.Scene!.Segments.Values, entry => Assert.Equal(look.Id, entry.LookId));
        Assert.Contains("Changes here also change Porch in Night", app.EditReach, StringComparison.Ordinal);
    });

    [Fact]
    public void A_stretchs_settings_are_saved_as_a_look_whole() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        app.SegmentPattern = true;
        app.PatternGap = 2;
        app.PatternBackground!.Picked = Avalonia.Media.Colors.Navy;
        Assert.True(app.EditsOwnSettings);

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Twinkle on navy"));
        await app.NewLookCommand.ExecuteAsync(null);

        Look look = app.Project.Looks.Single();
        Assert.Equal(("Twinkle on navy", 4, 2, "#000080"),
            (look.Name, look.Pattern!.Count, look.PatternGap!.Value, look.PatternBackground!.ToUpperInvariant()));
        Assert.Equal(look.Id, app.SelectedScene!.Scene!.Segments["roof"].LookId);
        Assert.True(app.EditsNamedLook);
    });

    [Fact]
    public void Changing_the_pattern_of_a_look_changes_the_look() => ui.Run(async () =>
    {
        MainViewModel app = await WithAlookOnBothAsync();

        app.SegmentPattern = true;
        app.PatternGap = 2;

        Assert.Equal(2, app.Project.Looks.Single().PatternGap);
        Assert.True(app.EditsNamedLook);
    });

    [Fact]
    public void Going_back_to_its_own_settings_leaves_the_look_alone() => ui.Run(async () =>
    {
        MainViewModel app = await WithAlookOnBothAsync();
        Look look = app.Project.Looks.Single();
        byte? speed = look.Speed;

        app.EditsOwnSettings = true;

        SceneEntry mine = app.SelectedScene!.Scene!.Segments["roof"];
        Assert.Null(mine.LookId);
        Assert.Equal((look.Effect, look.Speed), (mine.Effect, mine.Speed));

        // The same as the look at first, which must not be taken for wearing it.
        app.SegmentSpeed = 34;
        app.SegmentSpeed = speed ?? 128;

        Assert.True(app.EditsOwnSettings);
        Assert.Equal(speed, look.Speed);
        Assert.Equal(look.Id, app.SelectedScene!.Scene!.Segments["porch"].LookId);
    });

    [Fact]
    public void Nothing_can_be_changed_between_asking_for_a_look_and_choosing_one() => ui.Run(async () =>
    {
        MainViewModel app = await WithAlookOnBothAsync();
        app.EditsOwnSettings = true;

        app.EditsNamedLook = true;

        Assert.False(app.SettingsCanChange);
        Assert.Null(app.SegmentLook);
        Assert.Null(app.SelectedScene!.Scene!.Segments["roof"].LookId);

        app.SegmentLook = app.Looks.Single();

        Assert.True(app.SettingsCanChange);
        Assert.Equal(app.Project.Looks.Single().Id, app.SelectedScene!.Scene!.Segments["roof"].LookId);
    });

    [Fact]
    public void Switching_it_off_and_on_keeps_the_look() => ui.Run(async () =>
    {
        MainViewModel app = await WithAlookOnBothAsync();

        app.SegmentLitInScene = false;
        Assert.False(app.SegmentCanWearLook);

        app.SegmentLitInScene = true;
        Assert.Equal(app.Project.Looks.Single().Id, app.SelectedScene!.Scene!.Segments["roof"].LookId);
    });

    [Fact]
    public void Deleting_a_look_leaves_everything_showing_what_it_showed() => ui.Run(async () =>
    {
        MainViewModel app = await WithAlookOnBothAsync();
        app.SegmentSpeed = 35;

        await app.DeleteLookCommand.ExecuteAsync(null);

        Assert.Empty(app.Project.Looks);
        Assert.True(app.EditsOwnSettings);
        Assert.All(app.SelectedScene!.Scene!.Segments.Values, entry =>
        {
            Assert.Null(entry.LookId);
            Assert.Equal((byte?)35, entry.Speed);
        });
    });

    [Theory]
    [InlineData("change")]
    [InlineData("rename")]
    [InlineData("delete")]
    [InlineData("new")]
    public void Cancel_puts_the_looks_back(string what) => ui.Run(async () =>
    {
        MainViewModel app = await WithAlookOnBothAsync();
        Look look = app.Project.Looks.Single();
        byte? speed = look.Speed;
        Scene scene = app.SelectedScene!.Scene!;

        app.SelectedSegment = null;
        app.ShowSegmentEditor = async () =>
        {
            switch (what)
            {
                case "change": app.SegmentSpeed = 36; break;
                case "rename":
                    app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Other"));
                    await app.RenameLookCommand.ExecuteAsync(null);
                    break;
                case "delete": await app.DeleteLookCommand.ExecuteAsync(null); break;
                default: await app.NewLookCommand.ExecuteAsync(null); break;
            }

            return false;
        };

        await app.PickSegmentAsync(app.Project.Segments.Single(segment => segment.Id == "roof"));

        Assert.Same(look, app.Project.Looks.Single());
        Assert.Equal(("Glow", speed), (look.Name, look.Speed));
        Assert.Equal("Glow", app.Looks.Single().Name);
        Assert.All(scene.Segments.Values, entry => Assert.Equal(look.Id, entry.LookId));
    });

    private async Task<MainViewModel> WithAlookOnBothAsync()
    {
        MainViewModel app = await SceneAsync();

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Glow"));
        await app.NewLookCommand.ExecuteAsync(null);

        app.SelectedSegment = app.Project.Segments.Single(segment => segment.Id == "porch");
        app.EditsNamedLook = true;
        app.SegmentLook = app.Looks.Single();

        app.SelectedSegment = app.Project.Segments.Single(segment => segment.Id == "roof");
        return app;
    }

    private async Task<MainViewModel> SceneAsync()
    {
        FakeController controller = FakeController.Start(
            ["Solid", "Blink", "Colortwinkles"], null, null, FakeController.Key, on: true);
        _open.Add(controller);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "roof", Name = "Roofline", ControllerKey = FakeController.Key,
            Output = 1, Count = 40, SegmentId = 0,
        });
        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porch", ControllerKey = FakeController.Key,
            Output = 1, Count = 20, SegmentId = 1,
        });

        await app.AddDeviceAsync(controller.Host, null);
        app.ReadTheHouseAtStartup();

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Night"));
        await app.NewSceneCommand.ExecuteAsync(null);

        foreach (Segment segment in app.Project.Segments)
        {
            app.SelectedSegment = segment;
            app.SegmentLitInScene = true;
        }

        app.SelectedSegment = app.Project.Segments.Single(segment => segment.Id == "roof");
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
