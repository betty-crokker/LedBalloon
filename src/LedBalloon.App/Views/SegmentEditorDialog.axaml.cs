using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LedBalloon.App.ViewModels;

namespace LedBalloon.App.Views;

/// <summary>
/// One segment's appearance, in a window of its own.
/// <para>
/// This was a block in the side panel that took the panel over, so opening it hid the list of
/// segments it was opened from and a "Back to the whole house" button had to be added to put the
/// list back — a button whose only job was undoing the click that opened the editor. A window
/// closes, which is the same thing said by the frame rather than by a control.
/// </para>
/// <para>
/// The editing inside is live, exactly as it was when this lived in the panel: Sync means the same
/// thing here as everywhere else, so changes can be watched on the house while they are made. Cancel
/// therefore undoes rather than declines — it puts the segment back to what it was when this opened,
/// which the view model does, since it is the thing that knows what that was.
/// </para>
/// </summary>
public partial class SegmentEditorDialog : Window
{
    private bool _kept;

    public SegmentEditorDialog()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Opens the editor on whatever the view model has selected, and waits for the way out.
    /// </summary>
    /// <returns>True for OK, false for Cancel — and for the close button, which is a Cancel.</returns>
    public static async Task<bool> ShowAsync(Window owner, MainViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        var dialog = new SegmentEditorDialog { DataContext = viewModel };

        // Over the house rather than beside it, and nearly as large: the bars at the top have to
        // show a few hundred LEDs one by one.
        dialog.Width = Math.Clamp(owner.Bounds.Width - 100, dialog.MinWidth, 1500);
        dialog.Height = Math.Clamp(owner.Bounds.Height - 40, dialog.MinHeight, 1000);

        // Centered on a window near the bottom of the screen, OK and Cancel went off it.
        dialog.Opened += (_, _) => dialog.KeepOnScreen();

        // Owned by this window rather than by the main one, so the picker sits over the editor it
        // belongs to instead of behind it. Taken back afterwards: a swatch cannot be clicked once
        // this has closed, and a stale owner would be a window parented to something that is gone.
        viewModel.ShowColorPicker = slot => ColorPickerDialog.ShowAsync(dialog, slot);
        viewModel.ShowPaletteEditor = device =>
            PaletteEditorDialog.ShowAsync(
                dialog,
                viewModel.Project,
                viewModel.BuiltInPalettesFor(device),
                viewModel.PaletteSavedAsync,
                openOn: viewModel.SegmentPaletteChoice?.Id);

        try
        {
            await dialog.ShowDialog(owner);
        }
        finally
        {
            viewModel.ShowColorPicker = null;
            viewModel.ShowPaletteEditor = null;
        }

        return dialog._kept;
    }

    /// <summary>Moves the window, and shrinks it if it has to, so that all of it is on its screen.</summary>
    private void KeepOnScreen()
    {
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen)
        {
            return;
        }

        PixelRect room = screen.WorkingArea;
        Size frame = FrameSize ?? Bounds.Size;
        Size border = frame - Bounds.Size;

        double width = Math.Min(frame.Width, room.Width / screen.Scaling);
        double height = Math.Min(frame.Height, room.Height / screen.Scaling);

        if (width < frame.Width || height < frame.Height)
        {
            MinWidth = Math.Min(MinWidth, width - border.Width);
            MinHeight = Math.Min(MinHeight, height - border.Height);
            Width = width - border.Width;
            Height = height - border.Height;
        }

        Position = new PixelPoint(
            Math.Clamp(Position.X, room.X, Math.Max(room.X, room.Right - (int)Math.Ceiling(width * screen.Scaling))),
            Math.Clamp(Position.Y, room.Y, Math.Max(room.Y, room.Bottom - (int)Math.Ceiling(height * screen.Scaling))));
    }

    /// <summary>Opens the grid of effects on whatever this segment is running.</summary>
    private async void OnPickEffect(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        object? picked = await PickerDialog.PickAsync(
            this, "Effect", viewModel.SegmentEffects, viewModel.SegmentEffectChoice);

        if (picked is PickerOption effect)
        {
            viewModel.SegmentEffectChoice = effect;
        }
    }

    /// <summary>And the same for palettes, which is the same window with a different tile.</summary>
    private async void OnPickPalette(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        object? picked = await PickerDialog.PickAsync(
            this, "Palette", viewModel.SegmentPalettes, viewModel.SegmentPaletteChoice);

        if (picked is PaletteOption palette)
        {
            viewModel.SegmentPaletteChoice = palette;
        }
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        _kept = true;
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
