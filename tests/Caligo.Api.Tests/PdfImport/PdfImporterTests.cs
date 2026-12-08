using System.ClientModel;
using Caligo.Api.PdfImport;
using Caligo.Api.Tests.Screenshots;
using Caligo.Catalog.Infrastructure.PdfImports;
using Caligo.SharedKernel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Caligo.Api.Tests.PdfImport;

public class PdfImporterTests
{
    private const string Outline = """
        {"title":"Running a Small Night Radio",
         "headings":["Why a Night Radio","Choosing the Music","Keeping It Running"],
         "summary":"A small online radio can play through the night with little care. It served about 40 listeners on a normal night.",
         "keyPoints":[{"point":"One small server was enough.","quote":"so one small server was enough","page":1},
                      {"point":"Free disk space is checked first.","quote":"checks that two gigabytes are free","page":2},
                      {"point":"It played for a year.","quote":"played for a whole year without a break","page":2}],
         "tags":["radio","night"]}
        """;

    private static PdfImporter Importer(IChatClient chat) =>
        new(new PdfPages(new FakeOcr(), NullLogger<PdfPages>.Instance), new PdfImportAi(chat), TimeProvider.System,
            NullLogger<PdfImporter>.Instance)
        {
            Waits = [TimeSpan.Zero]
        };

    private static PdfImportWork Work() =>
        new(1, new Caller("writer-1", false, true), "night-radio.pdf", PdfPagesTests.Fixture("article-text.pdf"));

    [Fact]
    public async Task Server_errors_are_tried_again_until_the_draft_is_written()
    {
        var chat = new FlakyChatClient([503, 429], Outline);
        var steps = new List<PdfImportStep>();

        var result = await Importer(chat).RunAsync(Work(), step => { steps.Add(step); return Task.CompletedTask; }, CancellationToken.None);

        Assert.Equal(3, result.Attempts);
        Assert.Equal(3, chat.Calls);
        Assert.Equal("Running a Small Night Radio", result.Draft.Title);
        Assert.Equal(1, result.Draft.Dropped);
        Assert.Contains("## Choosing the Music", result.Draft.Content);
        Assert.Contains(steps, step => step is { Status: PdfImportStatus.Reading, Step: "Reading page 2 of 2" });
        Assert.Equal("Trying again (3 of 3)", steps[^1].Step);
    }

    [Fact]
    public async Task A_refused_request_is_not_tried_again()
    {
        var chat = new FlakyChatClient([400], Outline);

        var error = await Assert.ThrowsAsync<StatusException>(
            () => Importer(chat).RunAsync(Work(), _ => Task.CompletedTask, CancellationToken.None));

        Assert.Equal(400, error.Status);
        Assert.Equal(1, chat.Calls);
    }

    [Fact]
    public async Task The_job_gives_up_after_three_tries()
    {
        var chat = new FlakyChatClient([502, 502, 502], Outline);

        await Assert.ThrowsAsync<StatusException>(
            () => Importer(chat).RunAsync(Work(), _ => Task.CompletedTask, CancellationToken.None));

        Assert.Equal(PdfImporter.MaxAttempts, chat.Calls);
    }

    [Fact]
    public async Task A_pdf_without_any_text_stops_before_the_ai()
    {
        var builder = new PdfDocumentBuilder();
        builder.AddPage(PageSize.A4);
        var chat = new FlakyChatClient([], Outline);
        var work = new PdfImportWork(1, new Caller("writer-1", false, true), "blank.pdf", builder.Build());

        var problem = await Assert.ThrowsAsync<PdfProblem>(
            () => Importer(chat).RunAsync(work, _ => Task.CompletedTask, CancellationToken.None));

        Assert.Equal("No text was found in this PDF.", problem.Message);
        Assert.Equal(0, chat.Calls);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(408, true)]
    [InlineData(429, true)]
    [InlineData(500, true)]
    [InlineData(503, true)]
    [InlineData(400, false)]
    [InlineData(401, false)]
    [InlineData(402, false)]
    [InlineData(403, false)]
    public void Only_passing_failures_count_as_temporary(int status, bool temporary)
    {
        Assert.Equal(temporary, PdfImporter.Temporary(new StatusException(status), CancellationToken.None));
    }

    [Fact]
    public void Stopping_the_site_is_not_a_temporary_failure()
    {
        using var stopping = new CancellationTokenSource();
        stopping.Cancel();

        Assert.True(PdfImporter.Temporary(new TaskCanceledException(), CancellationToken.None));
        Assert.False(PdfImporter.Temporary(new TaskCanceledException(), stopping.Token));
        Assert.True(PdfImporter.Temporary(new HttpRequestException(), CancellationToken.None));
    }
}

internal sealed class StatusException : ClientResultException
{
    public StatusException(int status) : base($"The service answered {status}.")
    {
        Status = status;
    }
}

internal sealed class FlakyChatClient(int[] failures, string reply) : IChatClient
{
    public int Calls { get; private set; }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls++;

        if (Calls <= failures.Length)
        {
            throw new StatusException(failures[Calls - 1]);
        }

        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
