using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LedBalloon.Core;
using LedBalloon.Core.Models;

namespace LedBalloon.App.ViewModels;

/// <summary>
/// One controller, as Setup sees it.
/// <para>
/// <see cref="WledDevice"/> raises its events on background threads, so everything that touches an
/// observable property is marshalled onto the UI thread here. Doing it once, at the boundary, keeps
/// the rest of the view models free of dispatcher calls.
/// </para>
/// </summary>
public sealed partial class DeviceViewModel : ObservableObject, IAsyncDisposable
{
    private readonly WledDevice _device;
    private readonly string? _discoveredName;

    [ObservableProperty] private string _host;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isOn;
    [ObservableProperty] private double _brightness = 128;
    [ObservableProperty] private string _status = "Connecting...";
    [ObservableProperty] private WledCapabilities? _capabilities;
    [ObservableProperty] private WledState? _state;

    /// <summary>The name the user gave this controller, held in the project.</summary>
    [ObservableProperty] private string? _assignedName;

    /// <summary>
    /// Whether this controller corrects colors so they look as they were picked, or null until it
    /// has said. See <see cref="WledConfigClient.GetColorCorrectionAsync"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasColorCorrection))]
    [NotifyPropertyChangedFor(nameof(ColorsAreUncorrected))]
    private bool? _colorCorrection;

    public bool HasColorCorrection => ColorCorrection is not null;

    public bool ColorsAreUncorrected => ColorCorrection == false;

    /// <summary>Puts a switch bound to this back, after a change the controller would not take.</summary>
    public void ShowColorCorrectionAgain()
    {
        bool? was = ColorCorrection;
        ColorCorrection = null;
        ColorCorrection = was;
    }

    private bool _applyingRemoteState;

    public DeviceViewModel(string host, string? discoveredName = null)
    {
        _host = host;
        _discoveredName = discoveredName;
        _device = new WledDevice(host);

        _device.StateChanged += (_, state) => OnUi(() => ApplyRemoteState(state));
        _device.PropertyChanged += (_, e) => OnUi(() => OnDevicePropertyChanged(e.PropertyName));
        _device.Faulted += (_, ex) => OnUi(() => Status = ex.Message);
    }

    /// <summary>The device's stable identity: its MAC, which survives a new DHCP address.</summary>
    public string? DeviceKey => _device.Info?.DeviceKey;

    public WledDevice Device => _device;

    public WledInfo? Info => _device.Info;

    /// <summary>
    /// What to call this controller: the name the user chose, else whatever the device calls itself.
    /// The factory name is not unique — two Gledopto boxes are both "WLED-Gledopto" — which is why
    /// the assigned name wins.
    /// </summary>
    public string DisplayName =>
        !string.IsNullOrWhiteSpace(AssignedName) ? AssignedName!
        : _device.Info?.Name is { Length: > 0 } reported ? reported
        : _discoveredName ?? Host;

    public ObservableCollection<string> Effects { get; } = [];

    public ObservableCollection<string> Palettes { get; } = [];

    public ObservableCollection<WledPreset> Presets { get; } = [];

    public async Task ConnectAsync()
    {
        try
        {
            await _device.ConnectAsync();

            OnUi(() =>
            {
                Replace(Effects, _device.Effects);
                Replace(Palettes, _device.Palettes);
                Replace(Presets, _device.Presets);

                // Filling a collection in place leaves the property holding it unchanged, so
                // anything derived from these lists never hears that they arrived unless told.
                OnPropertyChanged(nameof(Effects));
                OnPropertyChanged(nameof(Palettes));
                OnPropertyChanged(nameof(Presets));

                if (_device.Info is { } info)
                {
                    Capabilities = WledCapabilities.From(info);
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(DeviceKey));
                    OnPropertyChanged(nameof(Info));
                }

                if (_device.State is { } current)
                {
                    ApplyRemoteState(current);
                }

                Status = Capabilities is null
                    ? "Connected."
                    : $"{Capabilities.LedCount} LEDs, {Effects.Count} effects, " +
                      $"{(Capabilities.HasWebSocket ? "live" : "polling")}";
            });

            // Which outputs this box has, and on which pins. Read on connect rather than when
            // something needs it: a segment has to say which output it is plugged into, and a
            // picker that is empty until you visit some other screen first is a trap.
            await RefreshOutputsAsync();
        }
        catch (Exception ex)
        {
            OnUi(() => Status = $"Could not connect: {ex.Message}");
        }
    }

    /// <summary>The controller's LED outputs, in the order it lists them. Output 1 is index 0.</summary>
    public ObservableCollection<LedBus> Outputs { get; } = [];

    /// <summary>Reads the outputs again, after something has changed them.</summary>
    public async Task RefreshOutputsAsync()
    {
        try
        {
            var config = new WledConfigClient(Host) { RemembersWhatItRead = true };
            IReadOnlyList<LedBus> wiring = await config.GetLedBusesAsync();
            bool? correcting = await config.GetColorCorrectionAsync();

            OnUi(() =>
            {
                Outputs.Clear();
                foreach (LedBus bus in wiring)
                {
                    Outputs.Add(bus);
                }

                OnPropertyChanged(nameof(Outputs));
                ColorCorrection = correcting;
            });
        }
        catch (Exception)
        {
            // A box that will not say how it is wired is not a reason to fail whatever asked.
        }
    }

    partial void OnAssignedNameChanged(string? value) => OnPropertyChanged(nameof(DisplayName));

    partial void OnIsOnChanged(bool value)
    {
        if (!_applyingRemoteState)
        {
            _device.SetPower(value);
        }
    }

    partial void OnBrightnessChanged(double value)
    {
        if (!_applyingRemoteState)
        {
            // Posting is safe at any rate: the coalescer merges and paces it for the hardware.
            _device.SetBrightness((byte)Math.Clamp(value, 0, 255));
        }
    }

    /// <summary>
    /// Records power the app has just asked for, without posting it back.
    /// </summary>
    /// <remarks>
    /// <see cref="IsOn"/> is otherwise only ever written by a report from the controller, which is
    /// right for a reading and wrong for a decision the app has already made and sent. Anything
    /// deciding what to do next - whether an edit can be seen, and so whether it is worth sending -
    /// would be acting on the state before the switch until the controller got round to confirming
    /// it, and on a controller whose socket has dropped, for as long as it stayed dropped.
    /// </remarks>
    public void NotePowerSent(bool on)
    {
        _applyingRemoteState = true;
        try
        {
            IsOn = on;
        }
        finally
        {
            _applyingRemoteState = false;
        }
    }

    /// <summary>Pushes state that came from the device into the UI without echoing it straight back.</summary>
    private void ApplyRemoteState(WledState state)
    {
        _applyingRemoteState = true;
        try
        {
            // The derived values first and State last. State is the announcement that everything
            // has moved, and anyone acting on it reads the rest - so raising it before the rest had
            // been written handed them the previous answer. The switch that says whether the house
            // is lit was reading IsOn one report behind, which on a house that had just been lit
            // meant it never caught up at all.
            IsOn = state.On ?? IsOn;
            Brightness = state.Brightness ?? Brightness;

            State = state;
        }
        finally
        {
            _applyingRemoteState = false;
        }
    }

    private void OnDevicePropertyChanged(string? propertyName)
    {
        switch (propertyName)
        {
            case nameof(WledDevice.IsConnected):
                IsConnected = _device.IsConnected;
                break;
            case nameof(WledDevice.DisplayName):
                OnPropertyChanged(nameof(DisplayName));
                break;
            case nameof(WledDevice.Presets):
                Replace(Presets, _device.Presets);
                OnPropertyChanged(nameof(Presets));
                break;
        }
    }

    private static void Replace<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
    {
        target.Clear();
        foreach (T item in source)
        {
            target.Add(item);
        }
    }

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    public ValueTask DisposeAsync() => _device.DisposeAsync();
}
