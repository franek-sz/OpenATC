namespace OpenATC.Server.Services;

public static class WakeCategory
{
    private static readonly HashSet<string> Super = ["A388", "A225"];
    private static readonly HashSet<string> Heavy =
    [
        "A306", "A30B", "A310", "A332", "A333", "A337", "A338", "A339", "A342", "A343", "A345", "A346", "A359", "A35K",
        "B741", "B742", "B743", "B744", "B748", "B74S", "B762", "B763", "B764", "B772", "B773", "B77L", "B77W", "B778", "B779",
        "B788", "B789", "B78X", "A124", "C5M", "C17", "DC10", "MD11", "IL76", "IL86", "IL96",
    ];

    public static string? Of(string? icaoType) => icaoType is null ? null
        : Super.Contains(icaoType) ? "SUPER"
        : Heavy.Contains(icaoType) ? "HEAVY"
        : null;
}
