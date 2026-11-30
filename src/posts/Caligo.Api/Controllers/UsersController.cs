using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Caligo.Api.Composition;
using Caligo.Api.Dtos;
using Caligo.Api.Services;

namespace Caligo.Api.Controllers;

[Route("api/admin/users")]
[ApiController]
[Authorize(Policy = MusicPolicies.ManageRoles)]
public class UsersController : ApiControllerBase
{
    private readonly UserRoles _roles;

    public UsersController(UserRoles roles)
    {
        _roles = roles;
    }

    [HttpGet]
    public async Task<PeoplePageDto> List([FromQuery] string? search, [FromQuery] int page = 1, CancellationToken cancellationToken = default) =>
        await _roles.ListAsync(search, page, cancellationToken);

    [HttpPut("{id}/role")]
    public async Task<IActionResult> SetRole(string id, SetRoleRequest request, CancellationToken cancellationToken) =>
        Respond(await _roles.SetByIdAsync(id, request.Role, CurrentCaller().UserId, cancellationToken));
}
