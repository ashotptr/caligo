using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Engine;
using Caligo.Posts.Infrastructure.Identity;

namespace Caligo.Api.Catalog;

public class HttpCatalogViewer : ICatalogViewer
{
    private readonly IHttpContextAccessor _http;
    private readonly MixtapeVisibility _visibility;
    private readonly IServiceProvider _services;
    private Task<HiddenMusic>? _hidden;
    private Task<HiddenMusic>? _public;
    private Task<IReadOnlySet<string>>? _curators;

    public HttpCatalogViewer(IHttpContextAccessor http, MixtapeVisibility visibility, IServiceProvider services)
    {
        _http = http;
        _visibility = visibility;
        _services = services;
    }

    public string? UserName
    {
        get
        {
            var user = _http.HttpContext?.User;

            return user?.Identity?.IsAuthenticated == true ? user.FindFirstValue(ClaimTypes.Name) : null;
        }
    }

    public bool IsAdministrator => _http.HttpContext?.User.IsInRole("Admin") == true;

    public Task<IReadOnlySet<string>> CuratorIdsAsync(CancellationToken cancellationToken = default) =>
        _curators ??= LoadCuratorsAsync();

    private async Task<IReadOnlySet<string>> LoadCuratorsAsync()
    {
        var users = _services.GetService<UserManager<ApplicationUser>>();
        var admins = users is null ? Array.Empty<ApplicationUser>() : (await users.GetUsersInRoleAsync("Admin")).ToArray();

        return admins.Select(user => user.Id).Append(MusicRequest.Curator).ToHashSet(StringComparer.Ordinal);
    }

    public Task<HiddenMusic> HiddenAsync(CancellationToken cancellationToken = default) =>
        _hidden ??= IsAdministrator
            ? _visibility.RemovedOnlyAsync(cancellationToken)
            : _visibility.HiddenForAsync(UserName, cancellationToken);

    public Task<HiddenMusic> PublicHiddenAsync(CancellationToken cancellationToken = default) =>
        _public ??= _visibility.HiddenForAsync(null, cancellationToken);
}
