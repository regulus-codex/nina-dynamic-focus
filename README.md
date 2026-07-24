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

`DynamicFocusDecision.cs` is based on the unit-tested Python
`astropipe.campaign.dynamic_focus.decide`, with additional fail-safe telemetry
and nudge-limit handling. Keep the two implementations aligned when tuning.

## Status

- ✅ Decision engine — complete, ported, matches the Python tests.
- ✅ Observation gathering — reads NINA's `IImageHistoryVM.ImageHistory`
  (HFR, star count, focuser temperature, guide RMS per sub) + mount altitude.
  **Compiles against the real NINA 3.2 API** (verified by `dotnet build`).
- ✅ Stable per-filter baseline — anchored to the first frames after the latest
  successful autofocus, so gradual degradation cannot move the baseline.
- ✅ NUDGE — awaits `IFocuserMediator.MoveFocuser`, honors sequence cancellation,
  and records temperature only after the move succeeds.
- ✅ AUTOFOCUS — hosts NINA's `RunAutofocus` in `TriggerRunner` and verifies that
  a successful autofocus report was appended before updating runtime state.
- ⚠️ Live/on-sky validation is still required before unattended use.

## Build

```
dotnet build -c Release
```

Output: `bin/Release/net8.0-windows/NINA.Plugin.DynamicFocus.dll`. NINA reference
assemblies come from the pinned official `NINA.Plugin` 3.2.0.9001 NuGet package.

Run the dependency-free decision regression suite with:

```
dotnet run --project tests/DynamicFocus.DecisionTests/DynamicFocus.DecisionTests.csproj -c Release
```

## Install (on Louie)

Copy the built DLL to
`%LOCALAPPDATA%\NINA\Plugins\3.0.0\DynamicFocus\` and restart NINA.

## Validate on Louie

1. Add the trigger alongside the built-in HFR trigger and confirm a real AF fires
   on an AUTOFOCUS decision.
2. Confirm a NUDGE finishes before the following exposure starts.
3. Validate against a known bad-seeing night: confirm VETO fires instead of the
   old thrash, and that NUDGE keeps HFR in band without full sweeps.
4. Remove the built-in HFR trigger only after those checks pass.
5. Tune `HfrTolerance` / `BadSeeingRms` / `NudgeThresholdSteps` from the live logs.

## Files

- `DynamicFocusDecision.cs` — pure decision engine (no NINA deps).
- `DynamicFocusTrigger.cs` — the sequence trigger: observation gathering, nudge,
  AF integration point.
- `DynamicFocusPlugin.cs` — `PluginBase` manifest entry.
- `Properties/AssemblyInfo.cs` — plugin manifest metadata.
- `DynamicFocus.csproj` — net8.0-windows, pinned to the NINA 3.2 SDK package.
