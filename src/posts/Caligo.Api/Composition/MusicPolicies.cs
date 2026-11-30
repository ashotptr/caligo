using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Caligo.Posts.Infrastructure.Identity;

namespace Caligo.Api.Composition;

public static class MusicPolicies
{
    public const string AddMusic = "AddMusic";
    public const string RemoveMusic = "RemoveMusic";
    public const string ApproveMusic = "ApproveMusic";
    public const string ManageRoles = "ManageRoles";

    private static readonly string[] Curators = { "Admin", "Writer" };
    private static readonly string[] Admins = { "Admin" };

    public static IServiceCollection AddMusicPolicies(this IServiceCollection services)
    {
        services.AddScoped<IAuthorizationHandler, FreshRoleHandler>();

        services.AddAuthorizationBuilder()
            .AddPolicy(AddMusic, policy => policy.RequireRole(Curators).AddRequirements(new FreshRoleRequirement(Curators)))
            .AddPolicy(RemoveMusic, policy => policy.RequireRole(Admins).AddRequirements(new FreshRoleRequirement(Admins)))
            .AddPolicy(ApproveMusic, policy => policy.RequireRole(Admins).AddRequirements(new FreshRoleRequirement(Admins)))
            .AddPolicy(ManageRoles, policy => policy.RequireRole(Admins).AddRequirements(new FreshRoleRequirement(Admins)));

        return services;
    }
}

public sealed record FreshRoleRequirement(IReadOnlyList<string> Roles) : IAuthorizationRequirement;

public sealed class FreshRoleHandler : AuthorizationHandler<FreshRoleRequirement>
{
    private readonly UserManager<ApplicationUser> _users;

    public FreshRoleHandler(UserManager<ApplicationUser> users)
    {
        _users = users;
    }

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, FreshRoleRequirement requirement)
    {
        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { } id ||
            await _users.FindByIdAsync(id) is not { } user)
        {
            return;
        }

        var stored = await _users.GetRolesAsync(user);

        if (requirement.Roles.Any(stored.Contains))
        {
            context.Succeed(requirement);
        }
    }
}
