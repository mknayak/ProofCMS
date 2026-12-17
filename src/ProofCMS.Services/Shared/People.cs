using ProofCMS.Core;
using ProofCMS.Repository;

namespace ProofCMS.Services.Shared;

/// <summary>How a user is shown to people: their name, else their email; the AI agent by its own name.</summary>
internal static class People
{
    public static async Task<string> NameAsync(IStoreSession s, string userId, CancellationToken ct)
    {
        if (userId == ReviewActors.AiAgentUserId) return ReviewActors.AiAgentName;
        var u = await s.Identity.GetUserAsync(userId, ct);
        return u is null ? userId : u.Name is { Length: > 0 } n ? n : u.Email;
    }
}
