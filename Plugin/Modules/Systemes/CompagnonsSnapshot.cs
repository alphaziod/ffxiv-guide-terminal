// Trust (compagnons de mission) data copied on the game thread. Levels live in the Trust window's
// agent data, which is only filled once the window has been opened, hence the null + local cache.

namespace GuideFFXIVTerminal;

internal sealed record TrustMember(uint MemberId, string Name, int Level, long Exp, long MaxExp, uint ClassJob);

/// <param name="Members">Members as shown by the Trust window, or null while the window data is not loaded.</param>
internal sealed record CompagnonsSnapshot(IReadOnlyList<TrustMember>? Members);

internal sealed class CompagnonsCacheFile
{
    public DateTimeOffset? ReadAt { get; set; }
    public List<TrustMember>? Members { get; set; }
}
