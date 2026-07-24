# Changelog

All notable changes to the Dynamic Focus plugin.

## [0.2.0.0] — 2026-07-24

### Fixed
- Wire NINA's `RunAutofocus` into `TriggerRunner` and require a successful AF
  report before recording a new focus anchor.
- Execute thermal nudges as awaited, cancellable trigger actions so the next
  exposure cannot race the focuser.
- Restrict decisions to upcoming LIGHT exposures and the active filter.
- Replace the rolling HFR baseline with a stable per-filter baseline formed from
  the first frames after the latest successful autofocus.
- Treat missing guide RMS and mount altitude as unknown conditions instead of
  ideal conditions.
- Back off only after a real failed autofocus attempt instead of inferring
  failure from one post-AF HFR sample.
- Validate tunables and cap blind thermal nudges with `MaxNudgeSteps`.

### Build
- Build reproducibly against the official `NINA.Plugin` 3.2.0.9001 NuGet package.
- Add a dependency-free decision regression suite and GitHub Actions build.

## [0.1.0.0] — 2026-07-23

Initial scaffold.

### Added
- **Decision engine** (`DynamicFocusDecision.cs`) — pure, NINA-free classifier
  returning HOLD / NUDGE / AUTOFOCUS / VETO. A faithful port of the unit-tested
  Python `astropipe.campaign.dynamic_focus.decide`.
- **Sequence trigger** (`DynamicFocusTrigger.cs`) — gathers HFR, star count,
  focuser temperature and guide RMS from `IImageHistoryVM.ImageHistory`, plus
  mount altitude, and runs the decision once per sub.
- **Thermal nudge** — moves the focuser by `ΔT × SlopeStepsPerC` via
  `IFocuserMediator.MoveFocuser`, avoiding a full AF sweep for predictable drift.
- **Vetoes** — anti-thrash after a failed AF, bad-seeing (guide RMS), cloud
  (star-count collapse) and low-altitude extinction.
- Tunables persisted with the sequence: `SlopeStepsPerC` (22.8), `HfrTolerance`
  (0.25), `NudgeThresholdSteps` (20), `BadSeeingRms` (2.0), `CloudStarFrac`
  (0.5), `LowAltDeg` (30), `ThrashCooldownSeconds` (600), `BaselineWindow` (8).

### Known limitations
- ⚠️ **The AUTOFOCUS invocation is not wired.** `Execute` runs `TriggerRunner`
  only if a `RunAutofocus` child has been hosted in it; otherwise it logs
  `"no RunAutofocus wired into TriggerRunner — decision was AUTOFOCUS but
  nothing ran"` and performs no autofocus. Do **not** remove NINA's built-in
  "Autofocus after HFR increase" trigger until this path is completed and
  verified against a live NINA.
- Not yet validated on-sky. Defaults derive from 786 Hocus Focus AF reports
  (six months) but have not been tuned against a live session.
