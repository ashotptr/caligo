using System.Text;
using Caligo.Api.Chat;
using Xunit;

namespace Caligo.Api.Tests.Chat;

public class ChatPartsTests
{
    [Fact]
    public void Framer_FindsStanzas_AcrossChunks_AndQuotedBrackets()
    {
        var framer = new XmppFramer();
        var text = "<?xml version='1.0'?><stream:stream from='a' xmlns='jabber:client' xmlns:stream='http://etherx.jabber.org/streams'>" +
            "<message from='r@c/x' id='a>b'><body>1 &lt; 2</body></message><presence from='r@c/y'/> " +
            "<iq type='result' id='q1'><query xmlns='x'><item name=\"a/b\"/></query></iq></stream:stream>";
        var bytes = Encoding.UTF8.GetBytes(text);
        var frames = new List<XmppFrame>();

        for (var start = 0; start < bytes.Length; start += 7)
        {
            frames.AddRange(framer.Push(bytes.AsSpan(start, Math.Min(7, bytes.Length - start))));
        }

        Assert.Equal(
            new[] { XmppFrameKind.StreamStart, XmppFrameKind.Stanza, XmppFrameKind.Stanza, XmppFrameKind.Stanza, XmppFrameKind.StreamEnd },
            frames.Select(frame => frame.Kind));
        Assert.Equal("a>b", XmppText.Parse(frames[1].Text).Attribute("id")!.Value);
        Assert.Equal("1 < 2", XmppText.Parse(frames[1].Text).Value);
        Assert.Equal("<presence from='r@c/y'/>", frames[2].Text);
        Assert.Equal("q1", XmppText.Parse(frames[3].Text).Attribute("id")!.Value);
    }

    [Fact]
    public void Framer_RefusesHugeStanzas()
    {
        var framer = new XmppFramer();

        framer.Push(Encoding.UTF8.GetBytes("<stream:stream xmlns:stream='s'><message>"));

        Assert.Throws<InvalidDataException>(() => framer.Push(new byte[XmppFramer.MaxStanzaBytes + 10]));
    }

    [Theory]
    [InlineData("Ann", "Ann")]
    [InlineData("  Ann   Lee  ", "Ann Lee")]
    [InlineData("<b>'Bob'</b>", "bBobb")]
    [InlineData("a&b@c/d", "abcd")]
    [InlineData("Աշոտ Պ.", "Աշոտ Պ.")]
    [InlineData("!!!", null)]
    [InlineData("", null)]
    public void Names_KeepOnlySafeCharacters(string given, string? expected)
    {
        Assert.Equal(expected, ChatNames.Clean(given));
    }

    [Fact]
    public void Names_AreCutToTheByteLimit_OnWholeCharacters()
    {
        var cut = ChatNames.Clean(new string('Ա', 40))!;

        Assert.True(Encoding.UTF8.GetByteCount(cut) <= ChatNames.MaxBytes);
        Assert.Equal(ChatNames.MaxBytes / 2, cut.Length);
    }

    [Fact]
    public void Names_GetANumber_WhenTaken_AndStillFit()
    {
        var full = new string('x', ChatNames.MaxBytes);

        Assert.Equal("Ann 2", ChatNames.Unique("Ann", new[] { "ann" }));
        Assert.Equal("Ann 3", ChatNames.Unique("Ann", new[] { "Ann", "Ann 2" }));
        Assert.True(Encoding.UTF8.GetByteCount(ChatNames.Unique(full, new[] { full })) <= ChatNames.MaxBytes);
        Assert.Equal("Guest-2", ChatNames.Guest(new[] { "Guest-1", "Guest-3" }));
    }

    [Theory]
    [InlineData("set/7", "set/07")]
    [InlineData("set/48", "set/48")]
    [InlineData("set/49", "")]
    [InlineData("own/ABCDEF12", "own/abcdef12")]
    [InlineData("own/../x", "")]
    [InlineData("https://example.test/a.png", "")]
    [InlineData(null, "")]
    public void Avatars_AreOnlyKnownPictures(string? given, string expected)
    {
        Assert.Equal(expected, ChatAvatars.Clean(given));
    }

    [Fact]
    public void Text_DropsCharactersXmlCannotCarry()
    {
        Assert.Equal("ab😀c", XmppText.Clean("a\u0001b😀\uD800c"));
        Assert.Equal("&lt;a href=&apos;x&apos;&gt;&amp;&quot;", XmppText.Escape("<a href='x'>&\""));
    }
}
