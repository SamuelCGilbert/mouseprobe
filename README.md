# MouseProbe

A small Windows tool that measures mouse stutter and helps you find what causes it.

Mouse stutter on Windows usually comes from one of two places:

- **Software holding the events back.** Every program with a low-level mouse hook
  (AutoHotkey, gesture tools, window-drag tools, KVM software such as Synergy)
  sits in the path of every mouse movement. Windows waits for each one before it
  delivers the event, so one slow hook makes the whole system stutter.
- **The mouse link dropping out.** The wireless receiver, the USB hub, or the
  driver stops delivering reports for a moment, and the cursor freezes and then jumps.

MouseProbe measures both, so you can tell them apart and test fixes with numbers
instead of guessing.

## Requirements

Windows 10 or 11. It is built with the C# compiler that ships with Windows
(.NET Framework 4.x), so you need no SDK.

## Build

```powershell
.\build.ps1
```

This writes `MouseProbe.exe` next to the script. Or download it from the
[Releases](../../releases) page.

## Quick test (probe mode)

```powershell
.\MouseProbe.exe --label before --out before.json
```

A window opens. Move the mouse in steady circles **inside that window** until it
says *Done* (8 s by default, set with `--seconds`). Stay inside the window:
Windows 11 throttles raw input for background windows, and focus-follows-mouse
setups move focus away.

The JSON result has three parts:

| Field | Meaning |
|---|---|
| `raw` | Raw input timing (what games read): `rateHz` should match your polling rate; `maxMs` and `hitches` show gaps. |
| `hook` | Timing seen by MouseProbe's own low-level hook. |
| `hookToRaw` | Delay from MouseProbe's hook to the raw input event. This grows when other programs' hooks answer slowly. Healthy: well under 1 ms. |

To find a slow program, run the probe, close the suspect, and run it again.

Example from the machine this tool was written for: one AutoHotkey script kept a mouse hook installed and reinstalled it every 30 s.

| | rate | worst gap | hookToRaw median |
|---|---|---|---|
| with the script | ~180-420 Hz | 93 ms | 2.1 ms |
| script fixed | 976 Hz | 10 ms | 0.18 ms |

## Long-running monitor

```powershell
.\MouseProbe.exe --monitor --wait 120 --out mouse-monitor.log
```

Runs hidden for `--wait` minutes while you use the PC normally, and logs gaps
in the mouse event stream that look like stutter:

```
10:30:04.364  gap   95.4 ms  burst   1  jump  39.7x  speed  1.93-> 6.00 px/ms  fg=chrome  DROPOUT (no events, then one big jump: receiver/USB/wireless)
```

| Verdict | What it means |
|---|---|
| `HELD` | Events arrived late, in a burst: a slow hook or a busy system. |
| `DROPOUT` | No events, then one big jump: the receiver, USB link or radio dropped reports and the mouse sent the saved-up movement at once. |

Gaps with neither a burst nor a jump are not logged: in testing they appeared
just as often with a wired mouse, so they are the hand pausing, not stutter.

The monitor adds its own small low-level hook while it runs.

## Limitations

MouseProbe sees mouse events as Windows delivers them. It cannot see short
wireless losses where the movement is simply dropped and the gap is under
~12 ms. Those can still feel like stutter. If a wireless mouse stutters but
MouseProbe looks clean, test it on a cable. If the cable fixes it, look at the
radio side: receiver placement, metal near the receiver (a desk frame or leg is
enough), and other 2.4 GHz devices such as wireless headset or microphone
dongles. Keep the receiver within ~30 cm of the mouse, in line of sight, and
a few cm away from metal.

## License

GPL-3.0. See [LICENSE](LICENSE).
