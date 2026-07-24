# Dynamic Focus (NINA plugin)

Focus supervisor for the Louie rig — companion to **Dynamic Cooling**. Replaces
NINA's blunt *"Autofocus after HFR increase"* trigger with a decision engine that
classifies **why** the focus metric moved before acting, so a full autofocus only
runs for a genuine defocus in good conditions.

## Why

Six months of Hocus Focus AF reports (786 runs, backfilled into `af_runs` on .49)
showed:

- Focus tracks temperature at **~22.8 steps/°C** — most corrections are a
  predictable nudge, not a full sweep.
- **37 % of Luminance autofocuses failed** — curve-fit failures in bad seeing —
  and the HFR trigger re-fired after every failure. One night: **46 AF runs, 34
  failed.** That thrash (GitHub #66, at scale) is the single biggest waste of
  clear-sky time (~68 h spent on AF over six months).

## Decision per sub — `DynamicFocusDecision.Decide`

| Action | When | Effect |
|--------|------|--------|
| **HOLD** | in focus, temperature stable | nothing |
| **NUDGE** | predicted thermal drift > threshold | move focuser by `ΔT × 22.8`, no AF |
| **AUTOFOCUS** | HFR degraded beyond thermal expectation, conditions good | run a confirming AF |
| **VETO** | HFR up from seeing / cloud / low altitude, or right after a failed AF | no AF |

`DynamicFocusDecision.cs` is a faithful, line-for-line port of the unit-tested
Python `astropipe.campaign.dynamic_focus.decide` (9 tests, incl. the 2026-07-22
thrash scenario). Keep the two in sync when tuning.

## Status — scaffold

- ✅ Decision engine — complete, ported, matches the Python tests.
- ✅ Observation gathering — reads NINA's `IImageHistoryVM.ImageHistory`
  (HFR, star count, focuser temperature, guide RMS per sub) + mount altitude.
  **Compiles against the real NINA 3.2 API** (verified by `dotnet build`).
- ✅ NUDGE — moves the focuser via `IFocuserMediator.MoveFocuser`.
- ⚠️ **AUTOFOCUS invocation** — the one piece needing a live NINA. NINA's
  `RunAutofocus` is built by NINA's DI container; the supported path is to host a
  `RunAutofocus` in this trigger's `TriggerRunner` and `await TriggerRunner.Run(...)`
  in `Execute` (mirrors the built-in HFR trigger's template). See the integration
  note in `DynamicFocusTrigger.Execute`. Cannot be tested without Louie/NINA.

## Build

```
dotnet build -c Release
```

Output: `bin/Release/net8.0-windows/NINA.Plugin.DynamicFocus.dll`. NINA reference
DLLs are resolved from `../refs/` (same set Dynamic Cooling uses).

## Install (on Louie)

Copy the built DLL to
`%LOCALAPPDATA%\NINA\Plugins\3.0.0\DynamicFocus\` and restart NINA.

## Wire up + test on Louie (blocked until Louie is on)

1. Finish the AUTOFOCUS path (host `RunAutofocus` in `TriggerRunner`) and confirm
   a real AF fires on an AUTOFOCUS decision.
2. Add the trigger to the sequence and **remove the built-in "Autofocus after HFR
   increase" trigger** (keep "Autofocus after temperature change" as a backstop, or
   let Dynamic Focus's NUDGE own thermal drift).
3. Validate against a known bad-seeing night: confirm VETO fires instead of the
   old thrash, and that NUDGE keeps HFR in band without full sweeps.
4. Tune `HfrTolerance` / `BadSeeingRms` / `NudgeThresholdSteps` from the live logs.

## Files

- `DynamicFocusDecision.cs` — pure decision engine (no NINA deps).
- `DynamicFocusTrigger.cs` — the sequence trigger: observation gathering, nudge,
  AF integration point.
- `DynamicFocusPlugin.cs` — `PluginBase` manifest entry.
- `Properties/AssemblyInfo.cs` — plugin manifest metadata.
- `DynamicFocus.csproj` — net8.0-windows, references `../refs/NINA.*.dll`.
