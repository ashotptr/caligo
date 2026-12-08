using Caligo.Api.PdfImport;
using Xunit;

namespace Caligo.Api.Tests.PdfImport;

public class PdfDraftTests
{
    private static readonly IReadOnlyList<PdfPage> Pages =
    [
        new(1, PageSource.Text,
        [
            "Running a Small Night Radio", "",
            "Most listeners arrive after ten in the evening, when the", "day is over and the house is quiet.", "",
            "Why a Night Radio", "",
            "The station served about 40 listeners on a normal night.", ""
        ]),
        new(2, PageSource.Scanned,
        [
            "Keeping It Running", "",
            "A health check runs every thirty seconds. When the stream", "stops, the player is re-", "started.", ""
        ])
    ];

    private static OutlineAnswer Answer(
        string? title = "Running a Small Night Radio",
        string? summary = "A small radio plays calm albums at night. It served about 40 listeners.",
        params string[] headings) =>
        new(title, headings.Length > 0 ? headings.ToList() : new List<string> { "Why a Night Radio", "Keeping It Running" }, summary,
            [
                new KeyPointAnswer("Listeners come late.", "Most listeners arrive after ten in the evening", 1),
                new KeyPointAnswer("The stream is watched.", "A health check runs every thirty seconds", 2)
            ],
            ["Radio", "night music", "x", "radio"]);

    [Fact]
    public void The_draft_is_made_of_the_pdfs_own_words()
    {
        var draft = PdfDraft.Build("night-radio.pdf", Pages, Answer());

        Assert.Equal("Running a Small Night Radio", draft.Title);
        Assert.Equal(0, draft.Dropped);
        Assert.Equal(new[] { "radio", "night music" }, draft.Tags);
        Assert.StartsWith("A small radio plays calm albums at night. It served about 40 listeners.\n\n**Key points**\n\n", draft.Content);
        Assert.Contains("- Listeners come late. (page 1)\n- The stream is watched. (page 2)", draft.Content);
        Assert.Contains("Most listeners arrive after ten in the evening, when the day is over and the house is quiet.", draft.Content);
        Assert.Contains("## Why a Night Radio\n\nThe station served about 40 listeners on a normal night.", draft.Content);
        Assert.Contains("## Keeping It Running\n\nA health check runs every thirty seconds.", draft.Content);
        Assert.Contains("the player is restarted.", draft.Content);
        Assert.DoesNotContain("Running a Small Night Radio", draft.Content);
    }

    [Fact]
    public void Made_up_headings_and_quotes_are_dropped_and_counted()
    {
        var answer = Answer(headings: ["Why a Night Radio", "Choosing the Hardware", "Keeping It Running"]) with
        {
            KeyPoints =
            [
                new KeyPointAnswer("Listeners come late.", "Most listeners arrive after ten in the evening", 1),
                new KeyPointAnswer("It never failed.", "it never failed once in a whole year", 2)
            ]
        };

        var draft = PdfDraft.Build("night-radio.pdf", Pages, answer);

        Assert.Equal(2, draft.Dropped);
        Assert.DoesNotContain("Choosing the Hardware", draft.Content);
        Assert.DoesNotContain("never failed", draft.Content);
        Assert.Contains("## Keeping It Running", draft.Content);
    }

    [Fact]
    public void A_quote_from_another_page_is_dropped()
    {
        var answer = Answer() with
        {
            KeyPoints = [new KeyPointAnswer("Listeners come late.", "Most listeners arrive after ten in the evening", 2)]
        };

        var draft = PdfDraft.Build("night-radio.pdf", Pages, answer);

        Assert.Equal(1, draft.Dropped);
        Assert.DoesNotContain("**Key points**", draft.Content);
    }

    [Fact]
    public void Summary_sentences_with_numbers_not_in_the_pdf_are_dropped()
    {
        var draft = PdfDraft.Build("night-radio.pdf", Pages, Answer(summary: "It served about 40 listeners. It ran for 99 nights."));

        Assert.Equal(1, draft.Dropped);
        Assert.StartsWith("It served about 40 listeners.\n\n", draft.Content);
        Assert.DoesNotContain("99", draft.Content);
    }

    [Fact]
    public void A_title_that_is_not_in_the_pdf_gives_way_to_the_file_name()
    {
        var draft = PdfDraft.Build("night_radio-notes.pdf", Pages, Answer(title: "A Guide to Pirate Radio"));

        Assert.Equal("night radio notes", draft.Title);
        Assert.Equal(1, draft.Dropped);
        Assert.Contains("Running a Small Night Radio", draft.Content);
    }

    [Fact]
    public void An_empty_answer_still_gives_the_whole_text()
    {
        var draft = PdfDraft.Build("notes.pdf", Pages, new OutlineAnswer(null, null, null, null, null));

        Assert.Equal("notes", draft.Title);
        Assert.Equal(0, draft.Dropped);
        Assert.Empty(draft.Tags);
        Assert.StartsWith("Running a Small Night Radio\n\nMost listeners arrive", draft.Content);
    }
}
