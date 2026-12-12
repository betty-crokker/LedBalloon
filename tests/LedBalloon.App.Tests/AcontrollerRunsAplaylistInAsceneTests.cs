using System.Text;
using System.Text.Json.Nodes;
using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// In a scene, a controller either shows the scene's own effects or runs a playlist. These follow a
/// playlist from the window it is made in, through a save, to a controller playing it.
/// </summary>
[Collection(UiThreadCollection.Name)]
public class AcontrollerRunsAplaylistInAsceneTests(UiThreadFixture ui) : IDisposable
{
    private const string North = "aa:bb:cc:dd:ee:ff";
    private const string South = "11:22:33:44:55:66";

    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-playlist-{Guid.NewGuid():N}.json");

    private readonly List<FakeController> _open = [];

    private FakeController OnNorth => _open[0];

    private FakeController OnSouth => _open[1];

    [Fact]
    public void One_save_puts_the_scenes_and_the_playlist_on_every_controller() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();
        await app.SaveProjectCommand.ExecuteAsync(null);

        foreach (FakeController controller in _open)
        {
            Assert.Equal(1, controller.Written.Count(name => name == "presets.json"));

            JsonObject held = Presets(controller);
            int[] slots = [.. held[$"{SlotOf(controller, "Evening")}"]!["playlist"]!["ps"]!
                .AsArray().Select(slot => (int)slot!)];

            Assert.Equal([SlotOf(controller, "Red"), SlotOf(controller, "Green")], slots);
        }

        await app.SaveProjectCommand.ExecuteAsync(null);
        Assert.Equal(1, OnNorth.Written.Count(name => name == "presets.json"));
    });

    [Fact]
    public void Showing_it_starts_the_playlist_once_the_controllers_have_it() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();
        Open(app, "Evening");
        await app.ShowOnTheHouseCommand.ExecuteAsync(null);

        Assert.Contains("Save, then show it again", app.Status, StringComparison.Ordinal);

        await app.SaveProjectCommand.ExecuteAsync(null);
        await Task.Delay(300);
        int before = OnSouth.Posts.Count;
        await app.ShowOnTheHouseCommand.ExecuteAsync(null);
        await Task.Delay(300);

        JsonNode sent = JsonNode.Parse(OnSouth.Posts.Skip(before).Last())!;
        Assert.Equal(SlotOf(OnSouth, "Evening"), (int)sent["ps"]!);
        Assert.Null(sent["seg"]);
        Assert.Equal("'Evening' is on the house.", app.Status);
    });

    [Fact]
    public void A_playing_playlist_is_recognised_and_another_scene_stops_it() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();
        await app.SaveProjectCommand.ExecuteAsync(null);
        Playing(app, "Evening", at: "Green");

        Assert.Equal("Evening", app.SceneOnTheHouse?.Name);
        Assert.Contains("now at Green", app.HouseStatus, StringComparison.Ordinal);

        int before = OnNorth.Posts.Count;
        Open(app, "Red");
        await app.ShowOnTheHouseCommand.ExecuteAsync(null);
        await Task.Delay(300);

        JsonNode sent = JsonNode.Parse(OnNorth.Posts.Skip(before).Last())!;
        Assert.Empty(sent["playlist"]!["ps"]!.AsArray());
        Assert.NotNull(sent["seg"]);
    });

    [Fact]
    public void Saving_a_change_to_a_playlist_that_is_playing_starts_it_again() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();
        await app.SaveProjectCommand.ExecuteAsync(null);
        Playing(app, "Evening", at: "Green");
        int before = OnNorth.Posts.Count;

        app.ShowPlaylists = editor =>
        {
            editor.Selected!.Steps[0].Minutes = 25;
            return Task.FromResult(editor.Check());
        };

        await app.OpenPlaylistsCommand.ExecuteAsync(null);
        Assert.Equal(before, OnNorth.Posts.Count);
        Assert.True(app.HasUnsavedChanges);

        await app.SaveProjectCommand.ExecuteAsync(null);

        Assert.Contains(
            OnNorth.Posts.Skip(before),
            post => JsonNode.Parse(post)?["ps"] is { } slot && (int)slot == SlotOf(OnNorth, "Evening"));
        Assert.Equal(15000, (int)Presets(OnNorth)[$"{SlotOf(OnNorth, "Evening")}"]!["playlist"]!["dur"]![0]!);
    });

    [Fact]
    public void The_choice_is_made_for_one_controller_at_a_time() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();
        Scene scene = Open(app, "Blue");

        app.SceneDetails[0].Runs!.RunsPlaylist = true;

        Assert.Equal([app.SceneDetails[0].Name], app.SceneDetails.Where(g => g.RunsPlaylist).Select(g => g.Name));
        Assert.Empty(app.SceneDetails[0].Segments);
        Assert.Equal(["Red", "Green"], app.SceneDetails[0].Runs!.Steps.Select(step => step.Name));
        Assert.NotEmpty(app.SceneDetails[1].Segments);

        // Back again, and what it showed before is still there.
        app.SceneDetails[0].Runs!.ShowsEffects = true;
        Assert.Empty(scene.Playlists);
        Assert.NotEmpty(app.SceneDetails[0].Segments);
        Assert.Equal(2, scene.Segments.Count);
    });

    [Fact]
    public void A_scene_in_a_playlist_cannot_run_one_or_be_removed() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();
        Open(app, "Red");

        Assert.False(app.SceneDetails[0].Runs!.CanRun);

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept));
        await app.DeleteSceneCommand.ExecuteAsync(app.SelectedScene);

        Assert.Contains(app.Project.Scenes, scene => scene.Name == "Red");
        Assert.Contains("cannot be removed while the playlist 'Holiday' uses it", app.Status, StringComparison.Ordinal);
    });

    [Fact]
    public void A_stretch_on_a_controller_running_a_playlist_is_not_edited() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();
        Scene scene = Open(app, "Evening");

        app.Mode = AppMode.Design;
        app.ShowSegmentEditor = () => throw new InvalidOperationException("There is nothing to edit here.");
        await app.PickSegmentAsync(app.Project.Segments[0]);

        Assert.Null(app.SelectedSegment);
        Assert.Empty(scene.Segments);
        Assert.Contains("runs the playlist 'Holiday'", app.Status, StringComparison.Ordinal);
    });

    [Fact]
    public void Cancelling_the_window_changes_nothing_and_OK_unchanged_is_not_a_change() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();
        await app.SaveProjectCommand.ExecuteAsync(null);
        string before = app.Project.Fingerprint();

        app.ShowPlaylists = editor =>
        {
            editor.Selected!.Name = "Something else";
            editor.Selected.Steps.Clear();
            return Task.FromResult(false);
        };
        await app.OpenPlaylistsCommand.ExecuteAsync(null);
        Assert.Equal(before, app.Project.Fingerprint());

        app.ShowPlaylists = editor => Task.FromResult(editor.Check());
        await app.OpenPlaylistsCommand.ExecuteAsync(null);
        Assert.Equal(before, app.Project.Fingerprint());
        Assert.False(app.HasUnsavedChanges);
    });

    [Fact]
    public void A_scene_that_plays_it_is_made_from_the_window() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();
        app.ShowPlaylists = editor => Task.FromResult(editor.CheckAndMakeScene());
        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Party"));

        await app.OpenPlaylistsCommand.ExecuteAsync(null);

        Scene made = app.Project.Scenes.Single(scene => scene.Name == "Party");
        Assert.Equal([South, North], made.Playlists.Keys.Order());
        Assert.Same(made, app.SelectedScene?.Scene);
    });

    [Fact]
    public void The_window_says_what_is_wrong_and_keeps_what_is_in_use() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();
        var editor = new PlaylistsViewModel(app.Project, null, _ => null);

        // Evening runs a playlist, so it is not something a playlist can show.
        Assert.Equal(["Blue", "Green", "Red"], editor.Selected!.Scenes.Select(scene => scene.Name));

        editor.RemovePlaylistCommand.Execute(null);
        Assert.Single(editor.Playlists);
        Assert.Contains("'Evening' runs it", editor.Problem, StringComparison.Ordinal);

        editor.NewPlaylistCommand.Execute(null);
        Assert.False(editor.Check());
        Assert.Contains("no scenes", editor.Problem, StringComparison.Ordinal);

        editor.Selected!.AddStepCommand.Execute(null);
        editor.Selected.AddStepCommand.Execute(null);
        editor.Selected.Steps[1].Minutes = 65;
        Assert.Equal("Once through takes 1 hour 15 minutes.", editor.Selected.Length);
        editor.Selected.MoveUpCommand.Execute(editor.Selected.Steps[1]);
        Assert.Equal([65, 10], editor.Selected.Steps.Select(step => step.Minutes!.Value));
        Assert.Equal([1, 2], editor.Selected.Steps.Select(step => step.Number));

        editor.Selected.Ending = 1;
        Assert.False(editor.Check());
        editor.Selected.Ending = 2;
        Assert.True(editor.Check());

        editor.Selected.Name = "holiday";
        editor.Keep();
        Assert.Equal(["Holiday", "holiday 2"], app.Project.Playlists.Select(list => list.Name));
    });

    // ---- The house ------------------------------------------------------------------------------

    /// <summary>
    /// Two controllers, three ordinary scenes, and "Evening", in which both run Red then Green.
    /// </summary>
    private async Task<MainViewModel> HouseAsync()
    {
        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        foreach ((string id, string key) in new[] { ("porch", North), ("roof", South) })
        {
            FakeController controller = FakeController.Start(["Solid", "Blink"], null, null, key, on: true);
            controller.Files["presets.json"] = Encoding.UTF8.GetBytes("""{ "0": {} }""");
            _open.Add(controller);

            app.Project.Segments.Add(new Segment
            {
                Id = id, Name = id, ControllerKey = key, Output = 1, Count = 10, SegmentId = 0,
            });
        }

        foreach (string name in new[] { "Evening", "Red", "Green", "Blue" })
        {
            var scene = new Scene { Id = name, Name = name };

            if (name != "Evening")
            {
                scene.Segments["porch"] = new SceneEntry { Effect = 1 };
                scene.Segments["roof"] = new SceneEntry { Effect = 1 };
            }

            app.Project.Scenes.Add(scene);
        }

        app.Project.Playlists.Add(new Playlist
        {
            Id = "holiday",
            Name = "Holiday",
            Steps = [new() { SceneId = "Red", Seconds = 600 }, new() { SceneId = "Green", Seconds = 300 }],
        });

        app.Project.Scenes[0].Playlists[North] = "holiday";
        app.Project.Scenes[0].Playlists[South] = "holiday";

        foreach (FakeController controller in _open)
        {
            await app.AddDeviceAsync(controller.Host, null);
        }

        app.ReadTheHouseAtStartup();
        app.HasUnsavedChanges = true;
        return app;
    }

    private static Scene Open(MainViewModel app, string name)
    {
        app.SelectedScene = app.Scenes.Single(row => row.Name == name);
        return app.SelectedScene.Scene!;
    }

    /// <summary>As the controllers report it part of the way through: the playlist, and the scene it has got to.</summary>
    private void Playing(MainViewModel app, string scene, string at)
    {
        app.ControllerStates = _open.ToDictionary(
            controller => controller.DeviceKey,
            controller => new WledState
            {
                On = true,
                Brightness = 128,
                Playlist = SlotOf(controller, scene),
                Preset = SlotOf(controller, at),
                Segments = [new WledSegment { Id = 0, Start = 0, Stop = 10, On = true, Effect = 1 }],
            });

        app.ReadSceneFromHouse();
    }

    private static JsonObject Presets(FakeController controller) =>
        JsonNode.Parse(controller.Files["presets.json"])!.AsObject();

    private static int SlotOf(FakeController controller, string name) => int.Parse(
        Presets(controller).Single(slot => (string?)slot.Value?["n"] == name).Key,
        System.Globalization.CultureInfo.InvariantCulture);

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
