using Actynote.Data;
using Actynote.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Actynote.Application.Auth;

/// <summary>Maps a verified identity to its <see cref="AppUser"/> row, creating it on first sign-in.</summary>
public sealed class UserProvisioner(ActynoteDbContext db)
{
    private static readonly TimeSpan SeenInterval = TimeSpan.FromMinutes(10);

    public async Task<Guid> EnsureUserAsync(AuthenticatedUser identity, CancellationToken ct)
    {
        var user = await FindAsync(identity, ct);
        var now = DateTimeOffset.UtcNow;

        if (user is null)
        {
            user = new AppUser
            {
                Id = Guid.CreateVersion7(), TenantId = identity.TenantId, ObjectId = identity.ObjectId,
                DisplayName = Clip(identity.DisplayName), CreatedAt = now, LastSeenAt = now,
            };
            db.AppUsers.Add(user);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // A parallel first request created the same user; use theirs.
                db.Entry(user).State = EntityState.Detached;
                user = await FindAsync(identity, ct) ?? throw new InvalidOperationException("User row could not be created.");
                return user.Id;
            }
            return user.Id;
        }

        // Keep the display name fresh and note activity, without writing on every request.
        var name = Clip(identity.DisplayName);
        if (now - user.LastSeenAt > SeenInterval || (name is not null && name != user.DisplayName))
        {
            user.LastSeenAt = now;
            if (name is not null) user.DisplayName = name;
            await db.SaveChangesAsync(ct);
        }
        return user.Id;
    }

    private Task<AppUser?> FindAsync(AuthenticatedUser identity, CancellationToken ct) =>
        db.AppUsers.FirstOrDefaultAsync(u => u.TenantId == identity.TenantId && u.ObjectId == identity.ObjectId, ct);

    private static string? Clip(string? s) => s is null ? null : s.Length <= 200 ? s : s[..200];
}
