using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("Dynamic Focus")]
[assembly: AssemblyDescription("Focus supervisor: predict from temperature, autofocus only for real defocus")]
[assembly: AssemblyCompany("Louie Observatory")]
[assembly: AssemblyProduct("Dynamic Focus")]
[assembly: AssemblyCopyright("Copyright © 2026")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]
[assembly: ComVisible(false)]
[assembly: Guid("f0c05d1a-2026-4d0c-9e11-2c0d1f0c05d1")]

[assembly: AssemblyMetadata("Homepage", "https://github.com/RegulusRemains/nina-dynamic-focus")]
[assembly: AssemblyMetadata("License", "MPL-2.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.mozilla.org/en-US/MPL/2.0/")]
[assembly: AssemblyMetadata("Repository", "https://github.com/RegulusRemains/nina-dynamic-focus")]
[assembly: AssemblyMetadata("ChangelogURL", "https://github.com/RegulusRemains/nina-dynamic-focus/blob/main/CHANGELOG.md")]
[assembly: AssemblyMetadata("Tags", "Focus,Autofocus,Temperature,Automation,Seeing")]
[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.0.0.3001")]
[assembly: AssemblyMetadata("FeaturedImageURL", "")]
[assembly: AssemblyMetadata("LongDescription", @"Dynamic Focus replaces NINA's blunt ""Autofocus after HFR increase"" trigger with a decision engine that classifies WHY the focus metric moved before acting — companion to Dynamic Cooling.

Grounded in six months of Hocus Focus autofocus reports from this rig:
- Focus tracks temperature at ~22.8 steps/°C — most moves are a predicted nudge, not a full sweep.
- 37% of Luminance autofocuses were curve-fit failures in bad seeing, and the HFR trigger re-fired after each one (one night: 46 AF runs, 34 failed). That thrash is the single biggest waste of clear-sky time.

Decision per sub (HOLD / NUDGE / AUTOFOCUS / VETO):
- Anti-thrash — back off after a failed or rejected AF instead of re-firing.
- Seeing veto — high guide RMS means the HFR rise is seeing, not focus.
- Cloud veto — a star-count collapse means transparency, not focus.
- Altitude veto — low-altitude extinction is not defocus.
- Thermal nudge — a predicted temperature drift moves the focuser without a sweep.
- Autofocus — only when HFR degrades beyond thermal expectation in good conditions.

The trigger constructs NINA's RunAutofocus sequence item directly, awaits thermal focuser moves, and keeps per-filter baselines anchored to the first frames after a successful autofocus. On-sky validation is still required before unattended use.")]
