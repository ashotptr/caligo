using Caligo.Api.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Caligo.Api.Chat;

[ApiController]
[Route("api/chat")]
public class ChatController : ApiControllerBase
{
    private readonly ChatHub _hub;
    private readonly ChatProfiles _profiles;

    public ChatController(ChatHub hub, ChatProfiles profiles)
    {
        _hub = hub;
        _profiles = profiles;
    }

    public sealed record ProfileDto(string Avatar);

    [HttpGet("status")]
    public ActionResult<ChatStatus> Status() => _hub.Enabled ? _hub.Status() : new ChatStatus(false, []);

    [Authorize]
    [HttpGet("profile")]
    public async Task<ActionResult<ProfileDto>> Profile(CancellationToken cancellationToken)
    {
        var userId = CurrentCaller().UserId;

        if (userId is null)
        {
            return Unauthorized();
        }

        var avatar = await _profiles.AvatarAsync(userId, cancellationToken);

        return new ProfileDto(ChatAvatars.Clean(avatar));
    }

    [Authorize]
    [HttpPut("profile")]
    public async Task<IActionResult> SaveProfile([FromBody] ProfileDto profile, CancellationToken cancellationToken)
    {
        var userId = CurrentCaller().UserId;

        if (userId is null)
        {
            return Unauthorized();
        }

        var avatar = ChatAvatars.Clean(profile.Avatar);

        if (avatar.Length == 0)
        {
            return BadRequest("Pick one of the pictures.");
        }

        if (!_profiles.Available)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        return await _profiles.SaveAsync(userId, avatar, cancellationToken) ? NoContent() : NotFound();
    }
}
