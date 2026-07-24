using NINA.Plugin.DynamicFocus;

var tests = new (string Name, Action Body)[] {
    ("holds when focus and temperature are stable", () => {
        var decision = Decide();
        Equal(FocusAction.Hold, decision.Action);
    }),
    ("nudges a safe predicted thermal move", () => {
        var decision = Decide(o => o.TempC = 12.0);
        Equal(FocusAction.Nudge, decision.Action);
        EqualDouble(45.6, decision.PredictedMoveSteps, 0.001);
    }),
    ("vetoes an oversized blind nudge while focus is good", () => {
        var decision = Decide(o => o.TempC = 40.0);
        Equal(FocusAction.Veto, decision.Action);
    }),
    ("autofocuses instead of making an oversized nudge when HFR is degraded", () => {
        var decision = Decide(o => {
            o.Hfr = 3.0;
            o.TempC = 40.0;
        });
        Equal(FocusAction.Autofocus, decision.Action);
    }),
    ("vetoes degraded HFR when guide RMS is unavailable", () => {
        var decision = Decide(o => {
            o.Hfr = 3.0;
            o.GuideRmsArcsec = double.NaN;
        });
        Equal(FocusAction.Veto, decision.Action);
    }),
    ("vetoes degraded HFR when altitude is unavailable", () => {
        var decision = Decide(o => {
            o.Hfr = 3.0;
            o.AltitudeDeg = double.NaN;
        });
        Equal(FocusAction.Veto, decision.Action);
    }),
    ("vetoes a star-count collapse", () => {
        var decision = Decide(o => {
            o.Hfr = 3.0;
            o.StarCount = 30;
        });
        Equal(FocusAction.Veto, decision.Action);
    }),
    ("autofocuses unexplained degraded HFR in good conditions", () => {
        var decision = Decide(o => o.Hfr = 3.0);
        Equal(FocusAction.Autofocus, decision.Action);
    }),
    ("backs off after an actual failed autofocus", () => {
        var decision = Decide(o => {
            o.Hfr = 3.0;
            o.LastAfFailed = true;
            o.SecondsSinceAf = 30;
        });
        Equal(FocusAction.Veto, decision.Action);
    }),
    ("keeps the focus baseline fixed as later HFR values degrade", () => {
        var initial = new[] { 2.00, 2.05, 2.10, 2.15 };
        var degraded = initial.Concat(new[] { 2.30, 2.50, 2.80, 3.10 });
        var originalBaseline = DynamicFocusDecision.StableBaseline(initial, 4);
        var laterBaseline = DynamicFocusDecision.StableBaseline(degraded, 4);
        EqualDouble(originalBaseline, laterBaseline, 0.0001);
    }),
};

var failed = 0;
foreach (var test in tests)
{
    try
    {
        test.Body();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
    }
}

Console.WriteLine($"{tests.Length - failed}/{tests.Length} tests passed");
return failed == 0 ? 0 : 1;

static FocusDecision Decide(Action<ObservationBuilder>? configure = null)
{
    var builder = new ObservationBuilder();
    configure?.Invoke(builder);
    return DynamicFocusDecision.Decide(builder.Build(), new FocusConfig());
}

static void Equal(FocusAction expected, FocusAction actual)
{
    if (expected != actual)
    {
        throw new InvalidOperationException($"expected {expected}, got {actual}");
    }
}

static void EqualDouble(double expected, double actual, double tolerance)
{
    if (Math.Abs(expected - actual) > tolerance)
    {
        throw new InvalidOperationException($"expected {expected}, got {actual}");
    }
}

sealed class ObservationBuilder
{
    public double Hfr { get; set; } = 2.0;
    public double HfrBaseline { get; set; } = 2.0;
    public double StarCount { get; set; } = 100;
    public double StarCountBaseline { get; set; } = 100;
    public double GuideRmsArcsec { get; set; } = 1.0;
    public double TempC { get; set; } = 10.0;
    public double TempAtLastAf { get; set; } = 10.0;
    public double AltitudeDeg { get; set; } = 60.0;
    public double SecondsSinceAf { get; set; } = double.MaxValue;
    public bool LastAfFailed { get; set; }

    public FocusObservation Build() => new()
    {
        Hfr = Hfr,
        HfrBaseline = HfrBaseline,
        StarCount = StarCount,
        StarCountBaseline = StarCountBaseline,
        GuideRmsArcsec = GuideRmsArcsec,
        TempC = TempC,
        TempAtLastAf = TempAtLastAf,
        AltitudeDeg = AltitudeDeg,
        SecondsSinceAf = SecondsSinceAf,
        LastAfFailed = LastAfFailed,
    };
}
