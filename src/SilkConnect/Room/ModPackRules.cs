namespace SilkConnect.Room;

internal static class ModPackRules
{
    internal static bool AllowTravel(bool connected, bool incapacitated, bool deathSpectate, bool watching) =>
        !connected || !(incapacitated || deathSpectate || watching);

    internal static bool WakeHealthBar(bool replica, int previous, int current) =>
        replica && current > 0 && current < previous;
}
