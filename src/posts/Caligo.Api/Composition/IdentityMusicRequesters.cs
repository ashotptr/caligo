using Microsoft.AspNetCore.Identity;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Posts.Infrastructure.Identity;

namespace Caligo.Api.Composition;

public class IdentityMusicRequesters : IMusicRequesters
{
    private readonly UserManager<ApplicationUser> _users;

    public IdentityMusicRequesters(UserManager<ApplicationUser> users)
    {
        _users = users;
    }

    public async Task<bool> CanAddAsync(string identityId, CancellationToken cancellationToken = default)
    {
        if (await _users.FindByIdAsync(identityId) is not { } user)
        {
            return false;
        }

        var roles = await _users.GetRolesAsync(user);

        return roles.Contains("Admin") || roles.Contains("Writer");
    }
}
