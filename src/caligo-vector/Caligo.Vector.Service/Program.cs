using System.Text.RegularExpressions;
using Caligo.Vector.Service;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(provider => new VectorStore(builder.Configuration["Vector:Folder"] ?? "/data/vector"));
builder.Services.AddHostedService<VectorSaver>();

var app = builder.Build();

var ids = new Regex("^[a-z]+:[0-9]{1,10}$", RegexOptions.Compiled);

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapGet("/stats", (VectorStore store) => Results.Ok(store.Stats()));

app.MapGet("/points", (VectorStore store) => Results.Ok(store.Points()));

app.MapPut("/points/{id}", (string id, PointRequest request, VectorStore store) =>
{
    if (!ids.IsMatch(id) || !VectorStore.Valid(request.Vector))
    {
        return Results.BadRequest("Send an id like post:12 and a 384-number vector.");
    }

    store.Upsert(id, request.Vector, request.Payload ?? new Dictionary<string, string>());

    return Results.NoContent();
});

app.MapDelete("/points/{id}", (string id, VectorStore store) =>
    store.Remove(id) ? Results.NoContent() : Results.NotFound());

app.MapPost("/search", (SearchRequest request, VectorStore store) =>
    VectorStore.Valid(request.Vector)
        ? Results.Ok(store.Search(request.Vector, request.K, request.Kinds))
        : Results.BadRequest("Send a 384-number vector."));

app.Run();

public partial class Program
{
}
