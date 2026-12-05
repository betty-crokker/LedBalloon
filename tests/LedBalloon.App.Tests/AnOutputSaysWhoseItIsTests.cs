using LedBalloon.App.ViewModels;
using LedBalloon.Core;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// The panel that edits an output says which controller it belongs to, and an output with nothing
/// on it says when the controller is still driving LEDs there.
/// <para>
/// "Output 2 · GPIO 2" alone did not say which of three controllers' output 2 was open. And North
/// Lower's GPIO 2 said "nothing on it" while the controller drove 30 LEDs into it - which is where
/// the 37 it reports came from, with nothing on screen to account for it.
/// </para>
/// </summary>
public class AnOutputSaysWhoseItIsTests
{
    [Fact]
    public void The_title_names_the_controller()
    {
        var output = new OutputGroup(2, "2") { ControllerName = "North Lower" };

        Assert.Equal("North Lower  ·  Output 2  ·  GPIO 2", output.Title);
        Assert.Equal("Output 2  ·  GPIO 2", output.Header);
    }

    [Fact]
    public void Nothing_on_it_says_what_the_controller_is_still_set_up_for()
    {
        var output = new OutputGroup(2, "2") { Bus = new LedBus(7, 30, [2], 0, false) };

        Assert.Equal("nothing on it (the controller is set up for 30 LEDs here)", output.Summary);
    }

    [Fact]
    public void And_plain_nothing_when_it_is_not()
    {
        Assert.Equal("nothing on it", new OutputGroup(2, "2").Summary);
    }
}
