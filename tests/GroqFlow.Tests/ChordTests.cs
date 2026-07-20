using GroqFlow.Core.Input;
using Xunit;
using static GroqFlow.Core.Input.CtrlWinChordTracker;

namespace GroqFlow.Tests;

// The Ctrl+Win chord contract: chord brackets fire exactly once per hold, the
// Win key is hidden from the OS only when it joined an already-held Ctrl, and
// hidden key-downs are always paired with hidden key-ups.
public class ChordTests
{
    private readonly CtrlWinChordTracker _t = new();

    [Fact]
    public void CtrlThenWinStartsChordAndHidesWin()
    {
        Assert.Equal((ChordEvent.None, false), _t.Handle(VK_LCONTROL, true));
        Assert.Equal((ChordEvent.Down, true), _t.Handle(VK_LWIN, true));
    }

    [Fact]
    public void ReleasingWinEndsChordAndHidesWinUp()
    {
        _t.Handle(VK_LCONTROL, true);
        _t.Handle(VK_LWIN, true);
        Assert.Equal((ChordEvent.Up, true), _t.Handle(VK_LWIN, false));
        // Ctrl release afterwards is a plain passthrough non-event.
        Assert.Equal((ChordEvent.None, false), _t.Handle(VK_LCONTROL, false));
    }

    [Fact]
    public void ReleasingCtrlFirstEndsChordButStillHidesLaterWinUp()
    {
        _t.Handle(VK_LCONTROL, true);
        _t.Handle(VK_LWIN, true);
        Assert.Equal((ChordEvent.Up, false), _t.Handle(VK_LCONTROL, false));
        // The OS never saw this Win go down, so it must not see it go up.
        Assert.Equal((ChordEvent.None, true), _t.Handle(VK_LWIN, false));
    }

    [Fact]
    public void WinFirstThenCtrlStartsChordWithoutHidingWin()
    {
        // The OS already saw the Win press (bare press), so it must also see the
        // release; Start is suppressed anyway because Ctrl lands during the hold.
        Assert.Equal((ChordEvent.None, false), _t.Handle(VK_LWIN, true));
        Assert.Equal((ChordEvent.Down, false), _t.Handle(VK_LCONTROL, true));
        Assert.Equal((ChordEvent.Up, false), _t.Handle(VK_LWIN, false));
    }

    [Fact]
    public void TypematicRepeatsFireNothingAndStayHidden()
    {
        _t.Handle(VK_LCONTROL, true);
        _t.Handle(VK_LWIN, true);
        Assert.Equal((ChordEvent.None, true), _t.Handle(VK_LWIN, true));   // repeat stays hidden
        Assert.Equal((ChordEvent.None, false), _t.Handle(VK_LCONTROL, true)); // ctrl repeat passes
    }

    [Fact]
    public void BareWinPressIsUntouched()
    {
        Assert.Equal((ChordEvent.None, false), _t.Handle(VK_LWIN, true));
        Assert.Equal((ChordEvent.None, false), _t.Handle(VK_LWIN, false));
    }

    [Fact]
    public void UnrelatedKeysAreIgnored()
    {
        Assert.Equal((ChordEvent.None, false), _t.Handle(0x41, true)); // 'A'
        _t.Handle(VK_LCONTROL, true);
        Assert.Equal((ChordEvent.None, false), _t.Handle(0x41, true));
    }

    [Fact]
    public void RightSideKeysWorkToo()
    {
        _t.Handle(VK_RCONTROL, true);
        Assert.Equal((ChordEvent.Down, true), _t.Handle(VK_RWIN, true));
        Assert.Equal((ChordEvent.Up, true), _t.Handle(VK_RWIN, false));
    }

    [Fact]
    public void ChordFiresOncePerHold()
    {
        _t.Handle(VK_LCONTROL, true);
        Assert.Equal(ChordEvent.Down, _t.Handle(VK_LWIN, true).Item1);
        // Second ctrl (other side) while active adds nothing.
        Assert.Equal(ChordEvent.None, _t.Handle(VK_RCONTROL, true).Item1);
        // Releasing one ctrl while the other is held keeps the chord alive.
        Assert.Equal(ChordEvent.None, _t.Handle(VK_RCONTROL, false).Item1);
        Assert.Equal(ChordEvent.Up, _t.Handle(VK_LWIN, false).Item1);
    }
}
