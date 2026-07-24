using NINA.Plugin;
using NINA.Plugin.Interfaces;
using System.ComponentModel.Composition;
using System.Threading.Tasks;

namespace NINA.Plugin.DynamicFocus
{

    /// <summary>
    /// Dynamic Focus — the focus-supervisor plugin (companion to Dynamic Cooling).
    ///
    /// Replaces NINA's blunt "Autofocus after HFR increase" trigger with a
    /// decision engine (<see cref="DynamicFocusDecision"/>) that classifies WHY the
    /// focus metric moved — thermal drift vs seeing vs cloud vs altitude vs a
    /// genuine defocus — and only runs a full autofocus for real defocus in good
    /// conditions. Everything else is a temperature-predicted nudge, a hold, or a
    /// veto. Grounded in six months of Hocus Focus AF reports (slope 22.8 steps/°C;
    /// 37% of L autofocuses were bad-seeing curve-fit thrash).
    /// </summary>
    [Export(typeof(IPluginManifest))]
    public class DynamicFocusPlugin : PluginBase
    {

        [ImportingConstructor]
        public DynamicFocusPlugin()
        {
        }

        public override Task Initialize()
        {
            return Task.CompletedTask;
        }

        public override Task Teardown()
        {
            return Task.CompletedTask;
        }
    }
}
