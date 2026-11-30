using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Caligo.Api.Dtos;
using Caligo.Posts.Infrastructure.Identity;
using Caligo.Posts.Infrastructure.Persistence;
using Caligo.SharedKernel;

namespace Caligo.Api.Services;

public class UserRoles
{
    public const string Admin = "Admin";
    public const string Writer = "Writer";
    public const string Reader = "Reader";
    public const int PageSize = 50;
    public const int MaxSearchLength = 100;

    private static readonly string[] Tiers = { Admin, Writer, Reader };

    private readonly UserManager<ApplicationUser> _users;
    private readonly ApplicationDbContext _db;

    public UserRoles(UserManager<ApplicationUser> users, ApplicationDbContext db)
    {
        _users = users;
        _db = db;
    }

    public async Task<PeoplePageDto> ListAsync(string? search, int page, CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);

        var roleIds = await _db.Roles.AsNoTracking()
            .Where(role => role.Name == Admin || role.Name == Writer)
            .ToDictionaryAsync(role => role.Name!, role => role.Id, cancellationToken);

        var adminId = roleIds.GetValueOrDefault(Admin);
        var writerId = roleIds.GetValueOrDefault(Writer);

        var users = _db.Users.AsNoTracking();
        var text = search?.Trim();

        if (!string.IsNullOrEmpty(text))
        {
            text = text.Length > MaxSearchLength ? text[..MaxSearchLength] : text;

            var name = _users.NormalizeName(text);
            var email = _users.NormalizeEmail(text);

            users = users.Where(user => user.NormalizedUserName!.Contains(name) || user.NormalizedEmail!.Contains(email));
        }

        var total = await users.CountAsync(cancellationToken);

        var rows = await users
            .Select(user => new
            {
                user.Id,
                user.UserName,
                user.Email,
                user.NormalizedUserName,
                Rank = _db.UserRoles.Any(link => link.UserId == user.Id && link.RoleId == adminId) ? 0
                    : _db.UserRoles.Any(link => link.UserId == user.Id && link.RoleId == writerId) ? 1
                    : 2
            })
            .OrderBy(user => user.Rank)
            .ThenBy(user => user.NormalizedUserName)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync(cancellationToken);

        var items = rows.Select(user => new PersonDto(user.Id, user.UserName ?? string.Empty, user.Email, Tiers[user.Rank])).ToList();

        return new PeoplePageDto(items, total, page, PageSize);
    }

    public async Task<Result<PersonDto>> SetByIdAsync(
        string id, string? role, string? actingUserId, CancellationToken cancellationToken = default) =>
        await SetAsync(await _users.FindByIdAsync(id), role, actingUserId, cancellationToken);

    public async Task<Result<PersonDto>> SetByNameAsync(string nameOrEmail, string? role, CancellationToken cancellationToken = default) =>
        await SetAsync(
            await _users.FindByNameAsync(nameOrEmail) ?? await _users.FindByEmailAsync(nameOrEmail),
            role,
            null,
            cancellationToken);

    private async Task<Result<PersonDto>> SetAsync(
        ApplicationUser? user, string? role, string? actingUserId, CancellationToken cancellationToken)
    {
        var tier = Tiers.FirstOrDefault(name => string.Equals(name, role?.Trim(), StringComparison.OrdinalIgnoreCase));

        if (tier is null)
        {
            return Result<PersonDto>.Invalid("Choose Admin, Writer or Reader.");
        }

        if (user is null)
        {
            return Result<PersonDto>.NotFound("There's no such account.");
        }

        if (user.Id == actingUserId)
        {
            return Result<PersonDto>.Conflict("You can't change your own role.");
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        var current = await _users.GetRolesAsync(user);

        if (current.Contains(Admin) && tier != Admin && (await _users.GetUsersInRoleAsync(Admin)).Count <= 1)
        {
            return Result<PersonDto>.Conflict("There must be at least one admin.");
        }

        var dropped = current.Where(name => Tiers.Contains(name) && name != tier).ToList();

        if (dropped.Count > 0 && !(await _users.RemoveFromRolesAsync(user, dropped)).Succeeded)
        {
            return Result<PersonDto>.Conflict("The role couldn't be changed. Try again.");
        }

        if (!current.Contains(tier) && !(await _users.AddToRoleAsync(user, tier)).Succeeded)
        {
            return Result<PersonDto>.Conflict("The role couldn't be changed. Try again.");
        }

        await transaction.CommitAsync(cancellationToken);

        return Result<PersonDto>.Ok(new PersonDto(user.Id, user.UserName ?? string.Empty, user.Email, tier));
    }
}
