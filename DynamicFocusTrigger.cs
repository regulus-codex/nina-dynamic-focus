using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Container;
using NINA.Sequencer.Interfaces;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.SequenceItem.Autofocus;
using NINA.Sequencer.Trigger;
using NINA.Sequencer.Validations;
using NINA.WPF.Base.Interfaces;
using NINA.WPF.Base.Interfaces.ViewModel;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.DynamicFocus
{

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
    public class DynamicFocusTrigger : SequenceTrigger, IValidatable
    {

        private readonly IImageHistoryVM imageHistoryVM;
        private readonly ITelescopeMediator telescopeMediator;
        private readonly IFocuserMediator focuserMediator;
        private readonly IProfileService profileService;
        private readonly ICameraMediator cameraMediator;
        private readonly IFilterWheelMediator filterWheelMediator;
        private readonly IAutoFocusVMFactory autoFocusVMFactory;

        // --- Tunables (persisted with the sequence) ---
        [JsonProperty] public double SlopeStepsPerC { get; set; } = 22.8;
        [JsonProperty] public double HfrTolerance { get; set; } = 0.25;
        [JsonProperty] public double NudgeThresholdSteps { get; set; } = 20.0;
        [JsonProperty] public double MaxNudgeSteps { get; set; } = 500.0;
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
        private IList<string> issues = new List<string>();

        [ImportingConstructor]
        public DynamicFocusTrigger(
            IImageHistoryVM imageHistoryVM,
            ITelescopeMediator telescopeMediator,
            IFocuserMediator focuserMediator,
            IProfileService profileService,
            ICameraMediator cameraMediator,
            IFilterWheelMediator filterWheelMediator,
            IAutoFocusVMFactory autoFocusVMFactory)
        {
            this.imageHistoryVM = imageHistoryVM;
            this.telescopeMediator = telescopeMediator;
            this.focuserMediator = focuserMediator;
            this.profileService = profileService;
            this.cameraMediator = cameraMediator;
            this.filterWheelMediator = filterWheelMediator;
            this.autoFocusVMFactory = autoFocusVMFactory;
            EnsureAutofocusRunner();
        }

        private DynamicFocusTrigger(DynamicFocusTrigger copy)
            : this(
                copy.imageHistoryVM,
                copy.telescopeMediator,
                copy.focuserMediator,
                copy.profileService,
                copy.cameraMediator,
                copy.filterWheelMediator,
                copy.autoFocusVMFactory)
        {
            CopyMetaData(copy);
            SlopeStepsPerC = copy.SlopeStepsPerC;
            HfrTolerance = copy.HfrTolerance;
            NudgeThresholdSteps = copy.NudgeThresholdSteps;
            MaxNudgeSteps = copy.MaxNudgeSteps;
            BadSeeingRms = copy.BadSeeingRms;
            CloudStarFrac = copy.CloudStarFrac;
            LowAltDeg = copy.LowAltDeg;
            ThrashCooldownSeconds = copy.ThrashCooldownSeconds;
            BaselineWindow = copy.BaselineWindow;
        }

        public override object Clone() => new DynamicFocusTrigger(this)
        {
            TriggerRunner = (SequentialContainer)TriggerRunner.Clone()
        };

        private FocusConfig CurrentConfig() => new FocusConfig
        {
            SlopeStepsPerC = SlopeStepsPerC,
            HfrTolerance = HfrTolerance,
            NudgeThresholdSteps = NudgeThresholdSteps,
            MaxNudgeSteps = MaxNudgeSteps,
            BadSeeingRms = BadSeeingRms,
            CloudStarFrac = CloudStarFrac,
            LowAltDeg = LowAltDeg,
            ThrashCooldownSeconds = ThrashCooldownSeconds,
        };

        public override bool ShouldTrigger(ISequenceItem previousItem, ISequenceItem nextItem)
        {
            if (!(nextItem is IExposureItem exposureItem)
                || !string.Equals(exposureItem.ImageType, "LIGHT", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (!TryBuildObservation(out var obs))
            {
                return false; // not enough history yet — let the sequence proceed
            }
            var d = DynamicFocusDecision.Decide(obs, CurrentConfig());
            lastDecision = d;
            Logger.Info($"DynamicFocus: {d.Action} — {d.Reason} (HFR {obs.Hfr:F2}/{obs.HfrBaseline:F2}, "
                        + $"rms {obs.GuideRmsArcsec:F2}\", alt {obs.AltitudeDeg:F0}°, "
                        + $"ΔT {obs.TempC - obs.TempAtLastAf:+0.0;-0.0}°C)");

            return d.Action == FocusAction.Nudge || d.Action == FocusAction.Autofocus;
        }

        public override async Task Execute(ISequenceContainer context, IProgress<ApplicationStatus> progress, CancellationToken token)
        {
            if (lastDecision.Action == FocusAction.Nudge)
            {
                await NudgeAsync(lastDecision.PredictedMoveSteps, token);
                return;
            }

            Logger.Info($"DynamicFocus: AUTOFOCUS — {lastDecision.Reason}");
            EnsureAutofocusRunner();
            var previousAf = imageHistoryVM.AutoFocusPoints?.LastOrDefault();
            try
            {
                await TriggerRunner.Run(progress, token);
                token.ThrowIfCancellationRequested();

                var completedAf = imageHistoryVM.AutoFocusPoints?.LastOrDefault();
                if (completedAf == null || ReferenceEquals(previousAf, completedAf)
                    || (previousAf != null && completedAf.Id <= previousAf.Id))
                {
                    throw new SequenceEntityFailedException("Dynamic Focus autofocus did not produce a successful autofocus report");
                }

                RecordTemperatureAnchor();
                lastAfUtc = DateTime.UtcNow;
                lastAfFailed = false;
            }
            catch
            {
                lastAfUtc = DateTime.UtcNow;
                lastAfFailed = true;
                throw;
            }
        }

        private async Task NudgeAsync(double steps, CancellationToken token)
        {
            if (!double.IsFinite(steps) || Math.Abs(steps) > MaxNudgeSteps)
            {
                throw new SequenceEntityFailedException($"Dynamic Focus refused unsafe nudge of {steps} steps");
            }

            var fi = focuserMediator.GetInfo();
            if (fi == null || !fi.Connected)
            {
                throw new SequenceEntityFailedException("Dynamic Focus cannot nudge because the focuser is disconnected");
            }

            long target = checked((long)fi.Position + (long)Math.Round(steps));
            if (target < 0 || target > int.MaxValue)
            {
                throw new SequenceEntityFailedException($"Dynamic Focus calculated invalid focuser target {target}");
            }

            Logger.Info($"DynamicFocus: nudging focuser {fi.Position} -> {target} ({steps:+0;-0} steps)");
            await focuserMediator.MoveFocuser((int)target, token);
            RecordTemperatureAnchor();
        }

        /// <summary>
        /// Assemble the decision inputs from NINA's image history + mount. Returns
        /// false until there is at least one recent light frame with a valid HFR.
        /// </summary>
        private bool TryBuildObservation(out FocusObservation obs)
        {
            obs = default;
            var history = imageHistoryVM?.ImageHistory;
            if (history == null || history.Count == 0) { return false; }

            // Light frames are kept chronological so the first frames after a
            // successful autofocus form a stable, non-rolling baseline.
            var lights = history
                .Where(p => p != null && !double.IsNaN(p.HFR) && p.HFR > 0 && IsLight(p.Type))
                .ToList();
            if (lights.Count == 0) { return false; }

            var latest = lights[lights.Count - 1];
            var selectedFilter = filterWheelMediator.GetInfo()?.SelectedFilter;
            if (selectedFilter != null && !string.Equals(latest.Filter, selectedFilter.Name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var lastAf = imageHistoryVM.AutoFocusPoints?.LastOrDefault();
            var sameFocusRun = lastAf == null
                ? lights
                : lights.Where(p => p.Id > lastAf.Id).ToList();
            var sameFilter = sameFocusRun
                .Where(p => string.Equals(p.Filter, latest.Filter, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (sameFilter.Count == 0) { return false; }

            latest = sameFilter[sameFilter.Count - 1];
            double hfrBaseline = DynamicFocusDecision.StableBaseline(sameFilter.Select(p => p.HFR), BaselineWindow);
            double starBaseline = DynamicFocusDecision.StableBaseline(sameFilter.Select(p => (double)p.Stars), BaselineWindow);

            double tempNow = latest.Temperature;
            if (double.IsNaN(tempNow))
            {
                var fi = focuserMediator.GetInfo();
                if (fi != null && fi.Connected) { tempNow = fi.Temperature; }
            }
            if (double.IsNaN(tempAtLastAf)) { tempAtLastAf = tempNow; }

            double altitude = double.NaN;
            try
            {
                var ti = telescopeMediator.GetInfo();
                if (ti != null && ti.Connected) { altitude = ti.Altitude; }
            }
            catch { /* mount info optional */ }

            double secondsSinceAf = lastAfUtc == DateTime.MinValue
                ? double.MaxValue
                : (DateTime.UtcNow - lastAfUtc).TotalSeconds;

            obs = new FocusObservation
            {
                Hfr = latest.HFR,
                HfrBaseline = hfrBaseline,
                StarCount = latest.Stars,
                StarCountBaseline = starBaseline,
                GuideRmsArcsec = latest.Rms > 0 ? latest.Rms : double.NaN,
                TempC = tempNow,
                TempAtLastAf = tempAtLastAf,
                AltitudeDeg = altitude,
                SecondsSinceAf = secondsSinceAf,
                LastAfFailed = lastAfFailed,
            };
            return true;
        }

        private void EnsureAutofocusRunner()
        {
            if (!TriggerRunner.GetItemsSnapshot().Any(item => item is RunAutofocus))
            {
                TriggerRunner.Add(new RunAutofocus(
                    profileService,
                    imageHistoryVM,
                    cameraMediator,
                    filterWheelMediator,
                    focuserMediator,
                    autoFocusVMFactory));
            }
        }

        private void RecordTemperatureAnchor()
        {
            var fi = focuserMediator.GetInfo();
            if (fi != null && fi.Connected && double.IsFinite(fi.Temperature))
            {
                tempAtLastAf = fi.Temperature;
            }
        }

        public IList<string> Issues
        {
            get => issues;
            set
            {
                issues = value;
                RaisePropertyChanged();
            }
        }

        public bool Validate()
        {
            var currentIssues = new List<string>();
            if (cameraMediator.GetInfo()?.Connected != true)
            {
                currentIssues.Add("Camera is not connected");
            }
            if (focuserMediator.GetInfo()?.Connected != true)
            {
                currentIssues.Add("Focuser is not connected");
            }
            if (!double.IsFinite(SlopeStepsPerC))
            {
                currentIssues.Add("SlopeStepsPerC must be finite");
            }
            if (!double.IsFinite(HfrTolerance) || HfrTolerance <= 0)
            {
                currentIssues.Add("HfrTolerance must be finite and greater than zero");
            }
            if (!double.IsFinite(NudgeThresholdSteps) || NudgeThresholdSteps < 0)
            {
                currentIssues.Add("NudgeThresholdSteps must be finite and non-negative");
            }
            if (!double.IsFinite(MaxNudgeSteps) || MaxNudgeSteps <= 0 || MaxNudgeSteps < NudgeThresholdSteps)
            {
                currentIssues.Add("MaxNudgeSteps must be finite and at least NudgeThresholdSteps");
            }
            if (!double.IsFinite(BadSeeingRms) || BadSeeingRms <= 0)
            {
                currentIssues.Add("BadSeeingRms must be finite and greater than zero");
            }
            if (!double.IsFinite(CloudStarFrac) || CloudStarFrac <= 0 || CloudStarFrac > 1)
            {
                currentIssues.Add("CloudStarFrac must be in the range (0, 1]");
            }
            if (!double.IsFinite(LowAltDeg) || LowAltDeg < 0 || LowAltDeg > 90)
            {
                currentIssues.Add("LowAltDeg must be in the range [0, 90]");
            }
            if (!double.IsFinite(ThrashCooldownSeconds) || ThrashCooldownSeconds < 0)
            {
                currentIssues.Add("ThrashCooldownSeconds must be finite and non-negative");
            }
            if (BaselineWindow < 1 || BaselineWindow > 1000)
            {
                currentIssues.Add("BaselineWindow must be between 1 and 1000");
            }
            Issues = currentIssues;
            return Issues.Count == 0;
        }

        public override void AfterParentChanged()
        {
            base.AfterParentChanged();
            Validate();
        }

        private static bool IsLight(string type) =>
            !string.IsNullOrEmpty(type) && type.Equals("LIGHT", StringComparison.OrdinalIgnoreCase);

        public override string ToString() => $"Trigger: DynamicFocus";
    }
}
