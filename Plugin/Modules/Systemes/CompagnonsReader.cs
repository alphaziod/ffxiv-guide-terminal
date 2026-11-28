// Game-thread part of `compagnons`: Trust member levels from AgentDawn (plain field reads, null checks everywhere).

using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace GuideFFXIVTerminal;

internal sealed partial class CompagnonsModule
{
    public unsafe object? ReadGame(GameReadContext context, GuideRequest request)
    {
        try
        {
            var agent = AgentDawn.Instance();
            if (agent is null || agent->Data is null)
                return new CompagnonsSnapshot(null);
            var data = agent->Data->MemberData;
            var members = new List<TrustMember>();
            var count = Math.Min((int)data.MemberEntriesCount, data.Members.Length);
            for (var index = 0; index < count; index++)
            {
                ref var entry = ref data.Members[index];
                // An entry never filled by the game has no level: the window was not opened yet.
                if (entry.Level == 0)
                    continue;
                members.Add(new TrustMember(entry.MemberId, entry.Name.ToString(), entry.Level, entry.Exp, entry.MaxExp, entry.ClassJob));
            }
            return new CompagnonsSnapshot(members.Count > 0 ? members : null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new CompagnonsSnapshot(null);
        }
    }
}
