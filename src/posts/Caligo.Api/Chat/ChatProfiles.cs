using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Chat;
using Caligo.Catalog.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Caligo.Api.Chat;

public class ChatProfiles
{
    private readonly StreamingDbContext _db;
    private readonly CatalogOptions _options;
    private readonly TimeProvider _time;

    public ChatProfiles(StreamingDbContext db, IOptions<CatalogOptions> options, TimeProvider time)
    {
        _db = db;
        _options = options.Value;
        _time = time;
    }

    public bool Available => _options.Enabled;

    public async Task<string?> AvatarAsync(string identityId, CancellationToken cancellationToken)
    {
        if (!Available)
        {
            return null;
        }

        return await (
            from link in _db.BlogUsers.AsNoTracking()
            join profile in _db.ChatProfiles.AsNoTracking() on link.UserId equals profile.UserId
            where link.IdentityId == identityId
            select profile.Avatar).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> SaveAsync(string identityId, string avatar, CancellationToken cancellationToken)
    {
        if (!Available)
        {
            return false;
        }

        var userId = await _db.BlogUsers.AsNoTracking()
            .Where(link => link.IdentityId == identityId)
            .Select(link => (int?)link.UserId)
            .FirstOrDefaultAsync(cancellationToken);

        if (userId is null)
        {
            return false;
        }

        var row = await _db.ChatProfiles.FirstOrDefaultAsync(profile => profile.UserId == userId, cancellationToken);
        var now = DateTime.SpecifyKind(_time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);

        if (row is null)
        {
            _db.ChatProfiles.Add(new ChatProfileRow { UserId = userId.Value, Avatar = avatar, UpdatedAt = now });
        }
        else
        {
            row.Avatar = avatar;
            row.UpdatedAt = now;
        }

        await _db.SaveChangesAsync(cancellationToken);

        return true;
    }
}
