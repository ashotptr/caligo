using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Caligo.Api.Usage;

[AttributeUsage(AttributeTargets.Method)]
public sealed class RecordActivityAttribute : Attribute, IAsyncActionFilter
{
    public RecordActivityAttribute(string kind)
    {
        Kind = kind;
    }

    public string Kind { get; }

    public string? Subject { get; set; }

    public string? OnlyWithQuery { get; set; }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var executed = await next();
        var http = executed.HttpContext;

        if (executed.Exception is not null || !Succeeded(executed.Result) ||
            (OnlyWithQuery is { } name && string.IsNullOrWhiteSpace(http.Request.Query[name])))
        {
            return;
        }

        var subject = Subject is { } key && context.RouteData.Values.TryGetValue(key, out var value)
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : null;

        http.RequestServices.GetRequiredService<IActivityRecorder>()
            .Record(Kind, http.User.FindFirstValue(ClaimTypes.NameIdentifier), subject);
    }

    private static bool Succeeded(IActionResult? result) =>
        result is IStatusCodeActionResult { StatusCode: var status } && (status ?? StatusCodes.Status200OK) is >= 200 and < 300;
}
