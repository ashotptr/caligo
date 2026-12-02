using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Caligo.Api.Usage;

namespace Caligo.Api.Controllers;

[Route("api/admin/activity")]
[ApiController]
[Authorize(Roles = "Admin")]
[EnableRateLimiting("reads")]
public class SiteActivityController : ControllerBase
{
    private readonly SiteActivityReport _report;

    public SiteActivityController(SiteActivityReport report)
    {
        _report = report;
    }

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int days = SiteActivityReport.DefaultDays, CancellationToken cancellationToken = default) =>
        Ok(await _report.ReportAsync(days, cancellationToken));
}
