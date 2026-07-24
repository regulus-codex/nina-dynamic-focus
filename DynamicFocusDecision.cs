using System;
using System.Collections.Generic;
using System.Linq;

namespace NINA.Plugin.DynamicFocus
{

    /// <summary>What the supervisor decided to do about the current focus metric.</summary>
    public enum FocusAction
    {
        Hold,        // in focus, do nothing
        Nudge,       // apply the temperature-predicted focuser move (no full AF)
        Autofocus,   // real defocus of unknown cause — run a confirming AF
        Veto         // an HFR rise NOT caused by focus (seeing/cloud/altitude/thrash)
    }

    public struct FocusDecision
    {
        public FocusAction Action;
        public string Reason;
        public double PredictedMoveSteps;
    }

    /// <summary>
    /// Tunables. Defaults come from the af_runs analysis (2026-07): slope 22.8
    /// steps/degC; failures were bad-seeing curve-fit thrash; altitude/SQM drive HFR.
    /// </summary>
    public class FocusConfig
    {
        public double SlopeStepsPerC = 22.8;
        public double HfrTolerance = 0.25;        // HFR rise over baseline before reacting
        public double NudgeThresholdSteps = 20.0; // predicted defocus that warrants a move
        public double MaxNudgeSteps = 500.0;      // never command a larger blind move
        public double BadSeeingRms = 2.0;         // guide RMS (arcsec) = too rough to AF
        public double CloudStarFrac = 0.5;        // stars below this frac of baseline = clouds
        public double LowAltDeg = 30.0;           // below this, blame the atmosphere
        public double ThrashCooldownSeconds = 600.0; // back off this long after a failed AF
    }

    /// <summary>The live inputs, gathered once per sub by the trigger.</summary>
    public struct FocusObservation
    {
        public double Hfr;
        public double HfrBaseline;        // expected HFR at focus
        public double StarCount;
        public double StarCountBaseline;
        public double GuideRmsArcsec;
        public double TempC;              // focuser temperature now
        public double TempAtLastAf;
        public double AltitudeDeg;
        public double SecondsSinceAf;
        public bool LastAfFailed;         // previous AF failed or was rejected as "worse"
    }

    /// <summary>
    /// Pure decision engine — a faithful C# port of
    /// astropipe.campaign.dynamic_focus.decide (unit-tested in Python). Classifies
    /// the cause of a focus-metric change and only autofocuses for genuine defocus
    /// in good conditions.
    /// </summary>
    public static class DynamicFocusDecision
    {
        /// <summary>
        /// Builds a fixed baseline from the first samples in a chronological
        /// focus run. Later degraded frames cannot move the baseline upward.
        /// </summary>
        public static double StableBaseline(IEnumerable<double> chronologicalValues, int sampleCount)
        {
            if (sampleCount < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(sampleCount));
            }
            var arr = chronologicalValues
                .Where(v => double.IsFinite(v))
                .Take(sampleCount)
                .OrderBy(v => v)
                .ToArray();
            if (arr.Length == 0) { return double.NaN; }
            int mid = arr.Length / 2;
            return arr.Length % 2 == 1 ? arr[mid] : (arr[mid - 1] + arr[mid]) / 2.0;
        }

        public static FocusDecision Decide(FocusObservation o, FocusConfig c)
        {
            double dtemp = o.TempC - o.TempAtLastAf;
            double predicted = dtemp * c.SlopeStepsPerC;   // signed steps
            double predictedMag = Math.Abs(predicted);

            // 1. Anti-thrash: never re-fire right after a failed/rejected AF.
            if (o.LastAfFailed && o.SecondsSinceAf < c.ThrashCooldownSeconds)
                return Mk(FocusAction.Veto, "recent AF failure - backing off (anti-thrash)", predicted);

            double hfrRise = o.Hfr - o.HfrBaseline;

            // 2. Focus fine -> move only if temperature predicts we are drifting out.
            if (hfrRise < c.HfrTolerance)
            {
                if (predictedMag > c.MaxNudgeSteps)
                    return Mk(FocusAction.Veto, $"predicted thermal move {predicted:+0;-0} steps exceeds safe nudge limit", predicted);
                if (predictedMag > c.NudgeThresholdSteps)
                    return Mk(FocusAction.Nudge, $"temp drift {dtemp:+0.0;-0.0}C -> predicted {predicted:+0;-0} steps", predicted);
                return Mk(FocusAction.Hold, "in focus, temperature stable", predicted);
            }

            // 3. HFR degraded - classify the cause BEFORE blaming focus.
            if (double.IsNaN(o.GuideRmsArcsec))
                return Mk(FocusAction.Veto, "HFR up but guide RMS is unavailable - conditions unknown", predicted);
            if (o.GuideRmsArcsec > c.BadSeeingRms)
                return Mk(FocusAction.Veto, $"HFR up but guiding {o.GuideRmsArcsec:0.0}\" - bad seeing, not focus", predicted);
            if (o.StarCountBaseline > 0 && o.StarCount < o.StarCountBaseline * c.CloudStarFrac)
                return Mk(FocusAction.Veto, "HFR up + star count collapsed - clouds/transparency, not focus", predicted);
            if (double.IsNaN(o.AltitudeDeg))
                return Mk(FocusAction.Veto, "HFR up but mount altitude is unavailable - conditions unknown", predicted);
            if (o.AltitudeDeg < c.LowAltDeg)
                return Mk(FocusAction.Veto, $"HFR up at {o.AltitudeDeg:0}deg altitude - extinction/seeing, not focus", predicted);

            // 4. HFR degraded, conditions good -> it IS focus.
            if (predictedMag > c.MaxNudgeSteps)
                return Mk(FocusAction.Autofocus, $"thermal correction {predicted:+0;-0} steps exceeds safe nudge limit - confirm with AF", predicted);
            if (predictedMag > c.NudgeThresholdSteps)
                return Mk(FocusAction.Nudge, $"HFR up and temp drifted {dtemp:+0.0;-0.0}C as predicted - thermal defocus", predicted);
            return Mk(FocusAction.Autofocus, "HFR up beyond thermal expectation, conditions good - confirm with AF", predicted);
        }

        private static FocusDecision Mk(FocusAction a, string reason, double predicted)
        {
            return new FocusDecision { Action = a, Reason = reason, PredictedMoveSteps = predicted };
        }
    }
}
