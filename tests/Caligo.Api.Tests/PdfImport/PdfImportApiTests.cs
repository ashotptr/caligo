using System.Net;
using System.Net.Http.Headers;
using Xunit;

namespace Caligo.Api.Tests.PdfImport;

public class PdfImportApiTests(SqliteApiFactory factory) : IClassFixture<SqliteApiFactory>
{
    private static MultipartFormDataContent Upload()
    {
        var file = new ByteArrayContent(PdfPagesTests.Fixture("article-text.pdf"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");

        return new MultipartFormDataContent { { file, "file", "night-radio.pdf" } };
    }

    [Fact]
    public async Task Starting_from_a_pdf_needs_an_account()
    {
        var response = await factory.CreateClient().PostAsync("/api/pdf-imports", Upload());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Readers_cannot_start_from_a_pdf()
    {
        var (client, _) = await Authenticated.ClientAsync(factory);

        var upload = await client.PostAsync("/api/pdf-imports", Upload());
        var status = await client.GetAsync("/api/pdf-imports/1");

        Assert.Equal(HttpStatusCode.Forbidden, upload.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, status.StatusCode);
    }

    [Theory]
    [InlineData("Writer")]
    [InlineData("Admin")]
    public async Task Without_the_catalog_writers_are_told_it_is_off(string role)
    {
        var (client, _) = await Authenticated.ClientAsync(factory, role);

        var upload = await client.PostAsync("/api/pdf-imports", Upload());
        var status = await client.GetAsync("/api/pdf-imports/1");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, upload.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status.StatusCode);
    }
}
