namespace GroqFlow.Core.Input;

// Pure state machine for the Ctrl+Win push-to-talk chord (Wispr Flow's default).
// Decides, per raw key event, whether the chord began/ended and whether the
// event must be hidden from the OS. The Win key is swallowed when it joins the
// chord: a Win press the OS *does* see opens the Start menu on release unless
// another key lands in between, and a swallowed key-down must always be paired
// with a swallowed key-up or the OS is left with a stuck modifier.
public sealed class CtrlWinChordTracker
{
    public const uint VK_LCONTROL = 0xA2;
    public const uint VK_RCONTROL = 0xA3;
    public const uint VK_LWIN = 0x5B;
    public const uint VK_RWIN = 0x5C;

    public enum ChordEvent { None, Down, Up }

    private bool _lCtrl, _rCtrl, _lWin, _rWin;
    private bool _active;
    private bool _winHidden; // the OS never saw the current Win hold

    private bool CtrlHeld => _lCtrl || _rCtrl;
    private bool WinHeld => _lWin || _rWin;

    public void Reset()
    {
        _lCtrl = _rCtrl = _lWin = _rWin = false;
        _active = false;
        _winHidden = false;
    }

    public (ChordEvent Event, bool Swallow) Handle(uint vk, bool down)
    {
        var isCtrl = vk is VK_LCONTROL or VK_RCONTROL;
        var isWin = vk is VK_LWIN or VK_RWIN;
        if (!isCtrl && !isWin) return (ChordEvent.None, false);

        var swallow = false;

        if (isWin)
        {
            var side = vk == VK_LWIN;
            var wasHeld = side ? _lWin : _rWin;
            if (down)
            {
                if (wasHeld)
                {
                    // Typematic repeat: stay consistent with whatever the initial
                    // press did.
                    swallow = _winHidden;
                }
                else if (CtrlHeld)
                {
                    // Win joining an already-held Ctrl is the chord starting —
                    // hide it so the OS never learns the Win key went down.
                    _winHidden = true;
                    swallow = true;
                }
                if (side) _lWin = true; else _rWin = true;
            }
            else
            {
                if (side) _lWin = false; else _rWin = false;
                if (_winHidden && !WinHeld)
                {
                    swallow = true;
                    _winHidden = false;
                }
            }
        }
        else
        {
            // Ctrl always passes through: a bare Ctrl press is harmless, and apps
            // must see it release cleanly.
            var side = vk == VK_LCONTROL;
            if (side) _lCtrl = down; else _rCtrl = down;
        }

        var nowActive = CtrlHeld && WinHeld;
        if (nowActive && !_active)
        {
            _active = true;
            return (ChordEvent.Down, swallow);
        }
        if (!nowActive && _active)
        {
            _active = false;
            return (ChordEvent.Up, swallow);
        }
        return (ChordEvent.None, swallow);
    }
}
