namespace Caligo.Catalog.Application.Abstractions;

public interface IMusicSync
{
    void Request();

    Task PublishedAsync(string folder);
}
