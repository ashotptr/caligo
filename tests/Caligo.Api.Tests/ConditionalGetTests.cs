using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using Caligo.Api.Catalog;
using Caligo.Api.Controllers;
using Xunit;

namespace Caligo.Api.Tests;

public class ConditionalGetTests
{
    private static readonly object Album = new { Title = "Record", Songs = new[] { "One", "Two" } };

    [Fact]
    public async Task AGet_IsSentWithAnETag_ThatEachUserRevalidates()
    {
        var (result, response) = await Run(HttpMethods.Get, Album);
        var file = Assert.IsType<FileContentResult>(result);

        Assert.Equal("{\"title\":\"Record\",\"songs\":[\"One\",\"Two\"]}", Encoding.UTF8.GetString(file.FileContents));
        Assert.Equal("application/json; charset=utf-8", file.ContentType);
        Assert.Matches("^\"[0-9a-f]{32}\"$", response.Headers.ETag.ToString());
        Assert.Equal("private, no-cache", response.Headers.CacheControl.ToString());
        Assert.Equal("Authorization", response.Headers.Vary.ToString());
    }

    [Fact]
    public async Task ARepeatWithTheSameETag_GetsNotModified_AndAChangeGetsANewOne()
    {
        var tag = (await Run(HttpMethods.Get, Album)).Response.Headers.ETag.ToString();

        var strong = await Run(HttpMethods.Get, Album, tag);
        var weak = await Run(HttpMethods.Get, Album, "W/" + tag);
        var changed = await Run(HttpMethods.Get, new { Title = "Other" }, tag);

        Assert.Equal(StatusCodes.Status304NotModified, Assert.IsType<StatusCodeResult>(strong.Result).StatusCode);
        Assert.Equal(StatusCodes.Status304NotModified, Assert.IsType<StatusCodeResult>(weak.Result).StatusCode);
        Assert.IsType<FileContentResult>(changed.Result);
        Assert.NotEqual(tag, changed.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task WritesAndErrors_AreLeftAlone()
    {
        var write = await Run(HttpMethods.Post, Album);
        var missing = await Run(HttpMethods.Get, Album, status: StatusCodes.Status404NotFound);

        Assert.IsType<ObjectResult>(write.Result);
        Assert.IsType<ObjectResult>(missing.Result);
        Assert.False(write.Response.Headers.ContainsKey(HeaderNames.ETag));
        Assert.False(missing.Response.Headers.ContainsKey(HeaderNames.ETag));
    }

    [Theory]
    [InlineData(typeof(CatalogController))]
    [InlineData(typeof(ContentController))]
    [InlineData(typeof(CollectionsController))]
    public void TheCatalogReads_UseIt(Type controller) =>
        Assert.NotNull(Attribute.GetCustomAttribute(controller, typeof(ConditionalGetAttribute)));

    private static async Task<(IActionResult Result, HttpResponse Response)> Run(
        string method, object value, string? ifNoneMatch = null, int status = StatusCodes.Status200OK)
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddOptions().BuildServiceProvider() };
        http.Request.Method = method;

        if (ifNoneMatch is not null)
        {
            http.Request.Headers.IfNoneMatch = ifNoneMatch;
        }

        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var context = new ResultExecutingContext(action, new List<IFilterMetadata>(), new ObjectResult(value) { StatusCode = status }, new object());

        await new ConditionalGetAttribute().OnResultExecutionAsync(context, () =>
            Task.FromResult(new ResultExecutedContext(action, new List<IFilterMetadata>(), context.Result, new object())));

        return (context.Result, http.Response);
    }
}
