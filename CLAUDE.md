# LedBalloon

A cross-platform desktop app for two Gledopto GL-C-616WL controllers running WLED 0.15.3 on a house.

The hard-won knowledge about measuring effects against hardware — what the capture tool does to the
other segments, why a batch sweep is not N captures, which of the three frame times you want, why a
single capture of a random effect is not evidence — lives in **`docs/measuring-effects.md`**, because
it is true for anybody working on this and not only for the person whose house it is. Read that
before changing anything about how an effect is drawn.

What stays here is the part that is only true of this house.

## The controllers

| Name  | LEDs | Notes |
|-------|------|-------|
| South | 310  | Roofline is segment 2, LEDs 25-309. The one to test on. |
| North | 356  | Two outputs, 308 and 48. Fair game now; its configuration was muddled for a long time and no longer is. |

Their addresses are not written down here, because this file is public and they are a fact about one
house rather than about the project. The app finds them by mDNS; `tools/wled.cs` takes an address or
an `.local` name as its first argument, and the ones for this house are in the app's own device list
and in the router.

Both run at a configured 42 frames a second (`hw.led.fps`). They spent a long time at 0, which
uncaps the rate and had them rendering flat out at 96 and 107. That is the symptom of a partial
configuration post: WLED's handler assigns `strip.setTargetFps(hw_led["fps"])` without checking the
key is present, so a document that omits it reads as zero. If you post a configuration, post the
whole document. Colour blending (`hw.led.cb`) is 0 on both.

## The rule that is not negotiable

- **Leave the lights off.** Every capture ends with everything dark, every segment, and any timed
  preset activations disabled. `tools/wled.cs` does this itself; if you drive a controller another
  way, do it yourself.

South is still the one to test effects on, because its roofline is the segment every capture here
was measured against — but that is a preference, not a rule. North may be read, configured and lit.

Both are set to come up **off** after a power cycle, and are to stay that way: `def.on` false and
`def.ps` 0 in the configuration, which is what the app's own "After a power cut" picker calls "come
back dark". A house that lights itself up at three in the morning because the power blinked is the
thing this setting exists to prevent.

Both halves of that matter, and the second one is the trap. The firmware applies the switch first
and then the boot preset on top, so a preset saved while the lights were on turns them on again
however `def.on` is set. South was found in exactly that state after the October power drop:
`def.on` false and `def.ps` 3, where slot 3 is "Fall" with `on: true` across all three segments —
the whole roofline would have come up lit. Setting the switch is not enough; clear the slot.

## Testing against the hardware

Expected and encouraged — it is how every effect here has been checked, and it has caught bugs that
no amount of reading the firmware would have. Daytime is preferred: the lights are on a house, and
running test patterns is less noticeable to passers-by and neighbours in daylight.

```bash
dotnet run tools/wled.cs -- state <south>
dotnet run tools/wled.cs -- capture <south> seg=2 from=25 to=309 fx=73 sx=0 ix=128 pal=11 ms=12000
dotnet run tools/wled.cs -- off <south>
```

`native/against-house-all.py` captures every effect off south twice and compares both runs against
the engine.

## Effects are not written here any more

`native/` compiles WLED's own source and the app calls it — see `native/README.md`. There used to be
118 hand-written ports with a test each; they are gone.
