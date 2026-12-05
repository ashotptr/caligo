using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Caligo.Api.Catalog;
using Caligo.Api.Dtos;
using Caligo.Catalog.Application.Accounts;
using Caligo.Catalog.Application.Activity;

namespace Caligo.Api.Controllers;

[Route("api/me")]
[ApiController]
[Authorize]
[RequireCatalog]
[EnableRateLimiting("reads")]
public class StreamingAccountController : ApiControllerBase
{
    private readonly StreamingAccountService _accounts;
    private readonly ActivityService _activity;
    private readonly LoveService _love;

    public StreamingAccountController(StreamingAccountService accounts, ActivityService activity, LoveService love)
    {
        _accounts = accounts;
        _activity = activity;
        _love = love;
    }

    [HttpGet("streaming-profile")]
    public async Task<IActionResult> GetProfile(CancellationToken cancellationToken) =>
        Respond(await _accounts.GetProfileAsync(CurrentCaller(), cancellationToken));

    [HttpPost("streaming-profile")]
    public async Task<IActionResult> CreateProfile(StreamingProfileRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest(ModelState);
        }

        var command = new CreateProfileCommand(
            request.FirstName, request.LastName, request.DateOfBirth, request.Gender, request.SubscriptionPlanId);

        return Respond(await _accounts.CreateProfileAsync(CurrentCaller(), command, cancellationToken));
    }

    [HttpGet("spending")]
    public async Task<IActionResult> GetSpending(CancellationToken cancellationToken) =>
        Respond(await _accounts.GetSpendingAsync(CurrentCaller(), cancellationToken));

    [HttpGet("history")]
    public async Task<IActionResult> GetHistory(CancellationToken cancellationToken) =>
        Respond(await _activity.GetHistoryAsync(CurrentCaller(), cancellationToken));

    [HttpGet("recommendations")]
    public async Task<IActionResult> GetRecommendations(CancellationToken cancellationToken) =>
        Respond(await _activity.GetRecommendationsAsync(CurrentCaller(), cancellationToken));

    [HttpGet("love")]
    public async Task<IActionResult> GetLove(CancellationToken cancellationToken) =>
        Respond(await _love.GetAsync(CurrentCaller(), cancellationToken));

    [HttpGet("notifications")]
    public async Task<IActionResult> GetNotifications(CancellationToken cancellationToken) =>
        Respond(await _activity.GetNotificationsAsync(CurrentCaller(), cancellationToken));
}
