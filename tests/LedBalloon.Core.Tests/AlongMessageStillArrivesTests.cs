using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// WLED drops a socket message too long for one network packet. A scene with a many-colored pattern
/// is that long, so it was saved to the controllers and never shown on them.
/// </summary>
public class AlongMessageStillArrivesTests
{
    [Fact]
    public async Task A_change_too_long_for_the_socket_goes_over_http()
    {
        await using var controller = new Controller();
        await using var device = new WledDevice(controller.Host);
        var open = new TaskCompletionSource();
        device.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WledDevice.IsConnected) && device.IsConnected)
            {
                open.TrySetResult();
            }
        };

        await device.ConnectAsync();
        await open.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await device.ApplyNowAsync(new WledState { Brightness = 10 });
        await device.ApplyNowAsync(Pattern(colors: 8));

        (string how, string sent) = await controller.NextAsync();
        Assert.Equal("socket", how);
        Assert.Contains("\"bri\":10", sent, StringComparison.Ordinal);

        (how, sent) = await controller.NextAsync();
        Assert.Equal("http", how);
        Assert.True(sent.Length > WledSocketClient.LongestMessage);
        Assert.Contains("\"id\":7", sent, StringComparison.Ordinal);
    }

    private static WledState Pattern(int colors) => new()
    {
        On = true,
        Segments =
        [
            .. Enumerable.Range(0, colors).Select(i => new WledSegment
            {
                Id = i, Start = i, Stop = 308, Grouping = 2, Spacing = 13, On = true, Brightness = 255,
                Effect = 74, Speed = 39, Intensity = 119, Palette = 2, Reverse = false,
                Custom1 = 128, Custom2 = 128, Custom3 = 16,
                PrimaryColor = new RgbColor(255, 170, 2), SecondaryColor = new RgbColor(183, 187, 184),
            }),
        ],
    };

    /// <summary>Answers just enough to be connected to, with a live socket, and notes how each change came.</summary>
    private sealed class Controller : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly BlockingCollection<(string How, string Sent)> _changes = [];
        private readonly Task _serving;

        public Controller()
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Host = $"127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
            }

            _listener.Prefixes.Add($"http://{Host}/");
            _listener.Start();
            _serving = Task.Run(ServeAsync);
        }

        public string Host { get; }

        public Task<(string How, string Sent)> NextAsync() => Task.Run(() =>
            _changes.TryTake(out (string, string) next, TimeSpan.FromSeconds(10))
                ? next
                : throw new TimeoutException("No change arrived."));

        private async Task ServeAsync()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                if (context.Request.IsWebSocketRequest)
                {
                    _ = ListenAsync((await context.AcceptWebSocketAsync(null)).WebSocket);
                    continue;
                }

                string reply = """{"state":{"on":true},"info":{"name":"Fake"},"effects":[],"palettes":[]}""";

                if (context.Request.HttpMethod == "POST")
                {
                    using var body = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                    _changes.Add(("http", await body.ReadToEndAsync()));
                    reply = """{"success":true}""";
                }
                else if (context.Request.Url!.AbsolutePath != "/json")
                {
                    context.Response.StatusCode = 404;
                }

                context.Response.Close(Encoding.UTF8.GetBytes(reply), willBlock: true);
            }
        }

        private async Task ListenAsync(WebSocket socket)
        {
            byte[] buffer = new byte[16 * 1024];

            try
            {
                while (await socket.ReceiveAsync(buffer, CancellationToken.None) is { Count: > 0 } got)
                {
                    _changes.Add(("socket", Encoding.UTF8.GetString(buffer, 0, got.Count)));
                }
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or HttpListenerException)
            {
                // The device has gone.
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Close();
            await _serving;
            _changes.Dispose();
        }
    }
}
