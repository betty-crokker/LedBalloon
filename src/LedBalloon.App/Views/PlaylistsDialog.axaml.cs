using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LedBalloon.App.ViewModels;

namespace LedBalloon.App.Views;

/// <summary>
/// The house's playlists, in a window of their own. Edits copies, so every way out but OK and
/// "Make a scene that plays this" leaves them as they were.
/// </summary>
public partial class PlaylistsDialog : Window
{
    private bool _kept;

    public PlaylistsDialog()
    {
        InitializeComponent();
    }

    /// <summary>Opens the playlists and waits for the way out. True when they are to be kept.</summary>
    public static async Task<bool> ShowAsync(Window owner, PlaylistsViewModel playlists)
    {
        ArgumentNullException.ThrowIfNull(playlists);

        var dialog = new PlaylistsDialog { DataContext = playlists };
        await dialog.ShowDialog(owner);

        return dialog._kept;
    }

    private void OnOk(object? sender, RoutedEventArgs e) =>
        CloseIf((DataContext as PlaylistsViewModel)?.Check() == true);

    private void OnMakeScene(object? sender, RoutedEventArgs e) =>
        CloseIf((DataContext as PlaylistsViewModel)?.CheckAndMakeScene() == true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void CloseIf(bool ready)
    {
        if (ready)
        {
            _kept = true;
            Close();
        }
    }
}
