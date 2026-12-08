using Caligo.Api.Screenshots;
using Microsoft.Extensions.AI;

namespace Caligo.Api.Tests.Screenshots;

internal sealed class FakeChatClient(params string[] replies) : IChatClient
{
    private readonly Queue<string> _replies = new(replies);

    public List<List<ChatMessage>> Calls { get; } = [];

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls.Add(messages.ToList());
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, _replies.Dequeue())));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

internal sealed class FakeOcr(params string[] rows) : IScreenOcr
{
    public IReadOnlyList<string> Read(byte[] picture, CancellationToken cancellationToken) => rows;

    public IReadOnlyList<string> Read(SkiaSharp.SKBitmap picture, CancellationToken cancellationToken) => rows;
}

internal sealed class FakeLinks(Dictionary<string, int>? ids = null, Dictionary<string, string>? lines = null) : IMusicLinks
{
    public Task<int?> ArtistIdAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult(ids is not null && ids.TryGetValue(name, out var id) ? id : (int?)null);

    public Task<int?> ContentIdAsync(string artist, string title, CancellationToken cancellationToken) =>
        Task.FromResult(ids is not null && ids.TryGetValue($"{title}|{artist}", out var id) ? id : (int?)null);

    public Task<string?> SongAlbumLineAsync(string artist, string title, CancellationToken cancellationToken) =>
        Task.FromResult(lines?.GetValueOrDefault($"{title}|{artist}"));

    public Task<string?> ArtistAlbumLineAsync(string artist, CancellationToken cancellationToken) =>
        Task.FromResult(lines?.GetValueOrDefault(artist));
}
