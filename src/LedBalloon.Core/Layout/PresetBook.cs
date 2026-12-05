using System.Text.Json.Nodes;

namespace LedBalloon.Core.Layout;

/// <summary>
/// One controller's preset file, read once and written back once.
/// <para>
/// A save publishes every scene to every controller, and each scene used to read the file afresh
/// and write it back on its own. Reading it once, changing it in memory scene by scene, and writing
/// it back once with a single backup is the same result for a fraction of the trips - and a tenth
/// of a second or more per trip is what a save was made of.
/// </para>
/// </summary>
public sealed class PresetBook : IAsyncDisposable
{
    private readonly WledFileSystemClient _files;
    private byte[]? _read;

    private PresetBook(string host, WledFileSystemClient files, byte[]? read, JsonObject presets)
    {
        Host = host;
        _files = files;
        _read = read;
        Presets = presets;
    }

    /// <summary>The controller this is the file of.</summary>
    public string Host { get; }

    /// <summary>The file as it stands, with whatever has been published into it so far.</summary>
    public JsonObject Presets { get; }

    /// <summary>True once something in it differs from what was read, so there is something to write.</summary>
    public bool Changed { get; set; }

    /// <summary>Reads a controller's preset file.</summary>
    public static async Task<PresetBook> OpenAsync(string host, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        var files = new WledFileSystemClient(host);

        try
        {
            byte[]? current = await files.DownloadAsync("presets.json", cancellationToken).ConfigureAwait(false);
            return new PresetBook(host, files, current, ScenePublisher.Read(host, current));
        }
        catch
        {
            files.Dispose();
            throw;
        }
    }

    /// <summary>Writes the file back if anything in it changed, keeping the old one beside it.</summary>
    /// <returns>True when it was written.</returns>
    public async Task<bool> FlushAsync(CancellationToken cancellationToken = default)
    {
        if (!Changed)
        {
            return false;
        }

        await ScenePublisher.WriteBackAsync(_files, _read, Presets, cancellationToken).ConfigureAwait(false);

        _read = System.Text.Encoding.UTF8.GetBytes(Presets.ToJsonString());
        Changed = false;
        return true;
    }

    public ValueTask DisposeAsync()
    {
        _files.Dispose();
        return ValueTask.CompletedTask;
    }
}
