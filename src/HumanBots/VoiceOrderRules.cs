namespace HumanBots;

internal static class VoiceOrderRules
{
    internal static bool IsCommand(string command) => command is
        "a" or "b" or "rush a" or "rush b" or "mid" or "default" or "eco" or "force" or "flash" or "smoke" or "?";

    internal const long MaxAgeMs = 2000, RepeatLockMs = 1500;

    // A queued order is acted on only while fresh, and not again within the repeat lock (accidental double press).
    internal static bool Accept(long now, long receivedAt, long? lastAcceptedAt) =>
        now - receivedAt is >= 0 and <= MaxAgeMs && (lastAcceptedAt is not { } last || now - last >= RepeatLockMs);
}
