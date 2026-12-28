using CounterStrikeSharp.API.Core;

namespace NadeSystem;

public partial class NadeSystemPlugin : BasePlugin
{
    // All instant/cheat special grenades from upstream CS2-Bot-NadeSystem were removed for strict human-rule parity:
    // - No smoke/flash spawned mid-defuse or mid-plant
    // - No instant foot-smoke while taking molotov damage and holding a rifle
    // - No instant retaliation HE on damage without swapping weapons
    // - No 2s teammate/self flash immunity
    // - No looping non-detonating decoy flash
}
