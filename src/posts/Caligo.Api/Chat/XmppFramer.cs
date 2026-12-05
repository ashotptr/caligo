using System.Text;

namespace Caligo.Api.Chat;

public enum XmppFrameKind
{
    StreamStart,
    Stanza,
    StreamEnd
}

public readonly record struct XmppFrame(XmppFrameKind Kind, string Text);

public sealed class XmppFramer
{
    public const int MaxStanzaBytes = 64 * 1024;

    private byte[] _buffer = new byte[8192];
    private int _length;
    private int _position;
    private int _depth;
    private bool _inTag;
    private byte _quote;
    private int _tagStart = -1;
    private int _stanzaStart = -1;

    public void Reset()
    {
        _length = 0;
        _position = 0;
        _depth = 0;
        _inTag = false;
        _quote = 0;
        _tagStart = -1;
        _stanzaStart = -1;
    }

    public IReadOnlyList<XmppFrame> Push(ReadOnlySpan<byte> data)
    {
        Append(data);

        var frames = new List<XmppFrame>();

        while (_position < _length)
        {
            var current = _buffer[_position];

            if (!_inTag)
            {
                if (current == (byte)'<')
                {
                    _inTag = true;
                    _tagStart = _position;
                }

                _position++;
                continue;
            }

            if (_quote != 0)
            {
                if (current == _quote)
                {
                    _quote = 0;
                }

                _position++;
                continue;
            }

            if (current == (byte)'\'' || current == (byte)'"')
            {
                _quote = current;
                _position++;
                continue;
            }

            if (current != (byte)'>')
            {
                _position++;
                continue;
            }

            _inTag = false;

            var end = _position + 1;
            var second = _buffer[_tagStart + 1];

            _position = end;

            if (second == (byte)'?' || second == (byte)'!')
            {
                continue;
            }

            if (second == (byte)'/')
            {
                _depth--;

                if (_depth == 1 && _stanzaStart >= 0)
                {
                    frames.Add(new XmppFrame(XmppFrameKind.Stanza, Text(_stanzaStart, end)));
                    _stanzaStart = -1;
                }
                else if (_depth <= 0)
                {
                    _depth = 0;
                    frames.Add(new XmppFrame(XmppFrameKind.StreamEnd, string.Empty));
                }

                continue;
            }

            var selfClosing = _buffer[end - 2] == (byte)'/';

            if (_depth == 0)
            {
                frames.Add(new XmppFrame(XmppFrameKind.StreamStart, Text(_tagStart, end)));
                _depth = selfClosing ? 0 : 1;
                continue;
            }

            if (_depth == 1)
            {
                if (selfClosing)
                {
                    frames.Add(new XmppFrame(XmppFrameKind.Stanza, Text(_tagStart, end)));
                    continue;
                }

                _stanzaStart = _tagStart;
            }

            if (!selfClosing)
            {
                _depth++;
            }
        }

        Compact();

        return frames;
    }

    private string Text(int start, int end) => Encoding.UTF8.GetString(_buffer, start, end - start);

    private void Append(ReadOnlySpan<byte> data)
    {
        if (_length + data.Length > _buffer.Length)
        {
            var size = _buffer.Length;

            while (size < _length + data.Length)
            {
                size *= 2;
            }

            Array.Resize(ref _buffer, size);
        }

        data.CopyTo(_buffer.AsSpan(_length));
        _length += data.Length;
    }

    private void Compact()
    {
        var keep = _stanzaStart >= 0 ? _stanzaStart : _inTag ? _tagStart : _position;

        if (_length - keep > MaxStanzaBytes)
        {
            throw new InvalidDataException("A stanza is too large.");
        }

        if (keep == 0)
        {
            return;
        }

        Buffer.BlockCopy(_buffer, keep, _buffer, 0, _length - keep);

        _length -= keep;
        _position -= keep;

        if (_stanzaStart >= 0)
        {
            _stanzaStart -= keep;
        }

        if (_inTag)
        {
            _tagStart -= keep;
        }
    }
}
