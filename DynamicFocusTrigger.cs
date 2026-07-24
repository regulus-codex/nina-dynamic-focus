using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Trigger;
using NINA.WPF.Base.Interfaces.ViewModel;
using Newtonsoft.Json;
using System;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.DynamicFocus {

    /// <summary>
    /// Dynamic Focus trigger — the intended drop-in replacement for NINA's
    /// "Autofocus after HFR increase" trigger.
    ///
    /// Before each exposure it builds a <see cref="FocusObservation"/> from the
    /// image history (HFR, star count, focuser temperature, guide RMS) plus the
    /// mount altitude, runs the <see cref="DynamicFocusDecision"/> engine, and:
    ///   * AUTOFOCUS -> ShouldTrigger returns true (NINA runs Execute -> a real AF)
    ///   * NUDGE     -> moves the focuser by the temperature-predicted step, no AF
    ///   * HOLD/VETO -> returns false (no AF), logging why (anti-thrash / seeing /
    ///                  cloud / altitude)
    ///
    /// SCAFFOLD STATUS: the decision + observation-gathering + nudge are complete.
    /// The AUTOFOCUS invocation in <see cref="Execute"/> is the one piece that must
    /// be wired and tested against a live NINA (see the integration note there),
    /// because NINA's RunAutofocus is constructed by NINA's own DI container.
    /// </summary>
    [ExportMetadata("Name", "Dynamic Focus")]
    [ExportMetadata("Description", "Autofocus only for real defocus — veto seeing/cloud/altitude, nudge on temperature drift")]
    [ExportMetadata("Category", "Focuser")]
    [Export(typeof(ISequenceTrigger))]
    [JsonObject(MemberSerialization.OptIn)]
    public class DynamicFocusTrigger : SequenceTrigger {

        private readonly IImageHistoryVM imageHistoryVM;
        private readonly ITelescopeMediator telescopeMediator;
        private readonly IFocuserMediator focuserMediator;

        // --- Tunables (persisted with the sequence) ---
        [JsonProperty] public double SlopeStepsPerC { get; set; } = 22.8;
        [JsonProperty] public double HfrTolerance { get; set; } = 0.25;
        [JsonProperty] public double NudgeThresholdSteps { get; set; } = 20.0;
        [JsonProperty] public double BadSeeingRms { get; set; } = 2.0;
        [JsonProperty] public double CloudStarFrac { get; set; } = 0.5;
        [JsonProperty] public double LowAltDeg { get; set; } = 30.0;
        [JsonProperty] public double ThrashCooldownSeconds { get; set; } = 600.0;
        /// <summary>How many recent light frames define the "at focus" baseline.</summary>
        [JsonProperty] public int BaselineWindow { get; set; } = 8;

        // --- Runtime state (not serialized) ---
        private FocusDecision lastDecision;
        private DateTime lastAfUtc = DateTime.MinValue;
        private double tempAtLastAf = double.NaN;
        private bool lastAfFailed = false;

        [ImportingConstructor]
        public DynamicFocusTrigger(
            IImageHistoryVM imageHistoryVM,
            ITelescopeMediator telescopeMediator,
            IFocuserMediator focuserMediator) {
            this.imageHistoryVM = imageHistoryVM;
            this.telescopeMediator = telescopeMediator;
            this.focuserMediator = focuserMediator;
        }

        private DynamicFocusTrigger(DynamicFocusTrigger copy)
            : this(copy.imageHistoryVM, copy.telescopeMediator, copy.focuserMediator) {
            CopyMetaData(copy);
            SlopeStepsPerC = copy.SlopeStepsPerC;
            HfrTolerance = copy.HfrTolerance;
            NudgeThresholdSteps = copy.NudgeThresholdSteps;
            BadSeeingRms = copy.BadSeeingRms;
            CloudStarFrac = copy.CloudStarFrac;
            LowAltDeg = copy.LowAltDeg;
            ThrashCooldownSeconds = copy.ThrashCooldownSeconds;
            BaselineWindow = copy.BaselineWindow;
        }

        public override object Clone() => new DynamicFocusTrigger(this);

        private FocusConfig CurrentConfig() => new FocusConfig {
            SlopeStepsPerC = SlopeStepsPerC,
            HfrTolerance = HfrTolerance,
            NudgeThresholdSteps = NudgeThresholdSteps,
            BadSeeingRms = BadSeeingRms,
            CloudStarFrac = CloudStarFrac,
            LowAltDeg = LowAltDeg,
            ThrashCooldownSeconds = ThrashCooldownSeconds,
        };

        public override bool ShouldTrigger(ISequenceItem previousItem, ISequenceItem nextItem) {
            if (!TryBuildObservation(out var obs)) {
                return false; // not enough history yet — let the sequence proceed
            }
            var d = DynamicFocusDecision.Decide(obs, CurrentConfig());
            lastDecision = d;
            Logger.Info($"DynamicFocus: {d.Action} — {d.Reason} (HFR {obs.Hfr:F2}/{obs.HfrBaseline:F2}, "
                        + $"rms {obs.GuideRmsArcsec:F2}\", alt {obs.AltitudeDeg:F0}°, "
                        + $"ΔT {obs.TempC - obs.TempAtLastAf:+0.0;-0.0}°C)");

            if (d.Action == FocusAction.Nudge) {
                TryNudge(d.PredictedMoveSteps);
                return false;
            }
            return d.Action == FocusAction.Autofocus;
        }

        public override async Task Execute(ISequenceContainer context, IProgress<ApplicationStatus> progress, CancellationToken token) {
            Logger.Info($"DynamicFocus: AUTOFOCUS — {lastDecision.Reason}");

            // INTEGRATION POINT (needs a live NINA to test):
            // NINA's RunAutofocus item is built by NINA's DI container, so the
            // supported way to fire a real AF from a trigger is to host a
            // RunAutofocus inside this trigger's TriggerRunner (a SequentialContainer
            // that SequenceTrigger already exposes) and run it here:
            //
            //     await TriggerRunner.Run(progress, token);
            //
            // The TriggerRunner is populated with a RunAutofocus by the plugin's
            // template/DataTemplate wiring (mirrors the built-in HFR trigger). Until
            // that is wired and tested on Louie, run whatever the runner holds.
            if (TriggerRunner != null && TriggerRunner.GetItemsSnapshot().Any()) {
                await TriggerRunner.Run(progress, token);
            } else {
                Logger.Warning("DynamicFocus: no RunAutofocus wired into TriggerRunner — decision was AUTOFOCUS but nothing ran. Wire the AF child (see Execute).");
            }

            // Record the AF anchor for the next decision cycle.
            var fi = focuserMediator.GetInfo();
            if (fi != null && fi.Connected && !double.IsNaN(fi.Temperature)) {
                tempAtLastAf = fi.Temperature;
            }
            lastAfUtc = DateTime.UtcNow;
            lastAfFailed = false; // reset; the next-frame HFR check below re-flags failure
        }

        /// <summary>Best-effort temperature-predicted focuser move (no AF sweep).</summary>
        private void TryNudge(double steps) {
            try {
                var fi = focuserMediator.GetInfo();
                if (fi == null || !fi.Connected) { return; }
                int target = fi.Position + (int)Math.Round(steps);
                Logger.Info($"DynamicFocus: nudging focuser {fi.Position} -> {target} ({steps:+0;-0} steps)");
                _ = focuserMediator.MoveFocuser(target, CancellationToken.None);
                tempAtLastAf = fi.Temperature; // predicted move consumes the drift
            } catch (Exception ex) {
                Logger.Warning($"DynamicFocus: nudge failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Assemble the decision inputs from NINA's image history + mount. Returns
        /// false until there is at least one recent light frame with a valid HFR.
        /// </summary>
        private bool TryBuildObservation(out FocusObservation obs) {
            obs = default;
            var history = imageHistoryVM?.ImageHistory;
            if (history == null || history.Count == 0) { return false; }

            // Most-recent light frames with a real HFR, newest first.
            var lights = history
                .Where(p => p != null && p.HFR > 0 && IsLight(p.Type))
                .Reverse()
                .ToList();
            if (lights.Count == 0) { return false; }

            var latest = lights[0];
            var baseWindow = lights.Skip(1).Take(BaselineWindow).ToList();
            double hfrBaseline = baseWindow.Count > 0 ? Median(baseWindow.Select(p => p.HFR)) : latest.HFR;
            double starBaseline = baseWindow.Count > 0 ? Median(baseWindow.Select(p => (double)p.Stars)) : latest.Stars;

            double tempNow = latest.Temperature;
            if (double.IsNaN(tempNow)) {
                var fi = focuserMediator.GetInfo();
                if (fi != null && fi.Connected) { tempNow = fi.Temperature; }
            }
            if (double.IsNaN(tempAtLastAf)) { tempAtLastAf = tempNow; }

            double altitude = 90.0;
            try {
                var ti = telescopeMediator.GetInfo();
                if (ti != null && ti.Connected) { altitude = ti.Altitude; }
            } catch { /* mount info optional */ }

            // Anti-thrash bookkeeping: if a recent AF didn't recover HFR, flag failure.
            double secondsSinceAf = lastAfUtc == DateTime.MinValue
                ? double.MaxValue
                : (DateTime.UtcNow - lastAfUtc).TotalSeconds;
            if (lastAfUtc != DateTime.MinValue && secondsSinceAf < ThrashCooldownSeconds
                && latest.HFR - hfrBaseline > HfrTolerance) {
                lastAfFailed = true;
            }

            obs = new FocusObservation {
                Hfr = latest.HFR,
                HfrBaseline = hfrBaseline,
                StarCount = latest.Stars,
                StarCountBaseline = starBaseline,
                GuideRmsArcsec = latest.Rms > 0 ? latest.Rms : 0.0,
                TempC = tempNow,
                TempAtLastAf = tempAtLastAf,
                AltitudeDeg = altitude,
                SecondsSinceAf = secondsSinceAf,
                LastAfFailed = lastAfFailed,
            };
            return true;
        }

        private static bool IsLight(string type) =>
            !string.IsNullOrEmpty(type) && type.Equals("LIGHT", StringComparison.OrdinalIgnoreCase);

        private static double Median(System.Collections.Generic.IEnumerable<double> values) {
            var arr = values.Where(v => !double.IsNaN(v)).OrderBy(v => v).ToArray();
            if (arr.Length == 0) { return double.NaN; }
            int mid = arr.Length / 2;
            return arr.Length % 2 == 1 ? arr[mid] : (arr[mid - 1] + arr[mid]) / 2.0;
        }

        public override string ToString() => $"Trigger: DynamicFocus";
    }
}
