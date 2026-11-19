using System.Net;
using System.Runtime.CompilerServices;
using LedBalloon.App.ViewModels;
using LedBalloon.Core.Discovery;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// A controller whose DHCP lease moves is the same controller at a new address.
/// <para>
/// The app always knew that much - controllers are keyed by MAC - but only acted on it during a
/// scan, and nothing started one but startup and the "Look again" button. A controller that moved
/// while the app was open was retried at its old address for the rest of the session.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class AcontrollerThatMovesIsFoundAgainTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-app-tests-{Guid.NewGuid():N}.json");

    [Fact]
    public void Is_followed_to_its_new_address() => ui.Run(async () =>
    {
        FakeController before = FakeController.Start("Solid");
        using FakeController after = FakeController.Start("Solid");

        var network = new Network();
        MainViewModel app = Started(network);

        await app.AddDeviceAsync(before.Host, null);
        DeviceViewModel lost = Assert.Single(app.Devices);
        app.SelectedDevice = lost;

        // The lease moves: the old address goes quiet and the same box answers at another.
        before.Dispose();
        network.Answering.Add(after.Host);

        Assert.True(await app.RelocateAsync(lost), app.Status);

        DeviceViewModel found = Assert.Single(app.Devices);
        Assert.Equal(after.Host, found.Host);
        Assert.Same(found, app.SelectedDevice);
        Assert.Equal(after.Host, app.Project.FindController(FakeController.Key)?.LastHost);
    });

    [Fact]
    public void But_not_to_a_different_controller_that_happens_to_answer() => ui.Run(async () =>
    {
        using FakeController ours = FakeController.Start("Solid");
        using FakeController stranger = FakeController.Start(
            ["Solid"], null, null, "11:22:33:44:55:66");

        var network = new Network();
        MainViewModel app = Started(network);

        await app.AddDeviceAsync(ours.Host, null);
        DeviceViewModel lost = Assert.Single(app.Devices);

        // Something else is on the network. It is not the box that went missing, and it is not
        // this search's business to add it.
        network.Answering.Add(stranger.Host);

        Assert.False(await app.RelocateAsync(lost));

        Assert.Same(lost, Assert.Single(app.Devices));
        Assert.Equal(ours.Host, lost.Host);
    });

    [Fact]
    public void And_a_rescan_that_finds_it_moved_counts_it_as_found() => ui.Run(async () =>
    {
        FakeController before = FakeController.Start("Solid");
        using FakeController after = FakeController.Start("Solid");

        MainViewModel app = Started(new Network());

        Assert.True(await app.AddDeviceAsync(before.Host, null));
        Assert.False(await app.AddDeviceAsync(before.Host, null));

        before.Dispose();

        // One in, one out, the count unchanged - and still a controller the scan has found.
        Assert.True(await app.AddDeviceAsync(after.Host, null));
        Assert.Equal(after.Host, Assert.Single(app.Devices).Host);
    });

    private MainViewModel Started(Network network) =>
        new(scanForControllers: false, AppPreferences.Load(_preferences), network);

    /// <summary>An mDNS browse that hears exactly the controllers a test says are answering.</summary>
    private sealed class Network : IWledDiscovery
    {
        public List<string> Answering { get; } = [];

        public async IAsyncEnumerable<WledDiscoveryResult> DiscoverAsync(
            TimeSpan scanTime,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (string host in Answering.ToList())
            {
                int port = int.Parse(host[(host.LastIndexOf(':') + 1)..]);
                yield return new WledDiscoveryResult("Fake", "wled-fake.local", IPAddress.Loopback, port);
            }

            await Task.CompletedTask;
        }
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
