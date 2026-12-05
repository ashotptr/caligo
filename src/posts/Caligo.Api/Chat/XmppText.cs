using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Caligo.Api.Chat;

public static class XmppText
{
    public static readonly XNamespace Client = "jabber:client";
    public static readonly XNamespace Streams = "http://etherx.jabber.org/streams";
    public static readonly XNamespace Tls = "urn:ietf:params:xml:ns:xmpp-tls";
    public static readonly XNamespace Sasl = "urn:ietf:params:xml:ns:xmpp-sasl";
    public static readonly XNamespace Bind = "urn:ietf:params:xml:ns:xmpp-bind";
    public static readonly XNamespace Session = "urn:ietf:params:xml:ns:xmpp-session";
    public static readonly XNamespace Stanzas = "urn:ietf:params:xml:ns:xmpp-stanzas";
    public static readonly XNamespace Muc = "http://jabber.org/protocol/muc";
    public static readonly XNamespace MucUser = "http://jabber.org/protocol/muc#user";

    public static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length + 16);

        foreach (var character in value)
        {
            builder.Append(character switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '\'' => "&apos;",
                '"' => "&quot;",
                _ => character.ToString()
            });
        }

        return builder.ToString();
    }

    public static string Clean(string value)
    {
        var builder = new StringBuilder(value.Length);

        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];

            if (char.IsHighSurrogate(character) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
            {
                builder.Append(character).Append(value[index + 1]);
                index++;
                continue;
            }

            if (char.IsSurrogate(character) || !XmlConvert.IsXmlChar(character))
            {
                continue;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    public static XElement Parse(string stanza)
    {
        var wrapped = XElement.Parse(
            $"<w xmlns='{Client}' xmlns:stream='{Streams}'>{stanza}</w>",
            LoadOptions.None);

        return wrapped.Elements().First();
    }

    public static (string Bare, string? Resource) Split(string? jid)
    {
        if (string.IsNullOrEmpty(jid))
        {
            return (string.Empty, null);
        }

        var slash = jid.IndexOf('/');

        return slash < 0 ? (jid, null) : (jid[..slash], jid[(slash + 1)..]);
    }
}
