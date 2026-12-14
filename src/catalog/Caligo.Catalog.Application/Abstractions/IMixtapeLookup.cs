using Caligo.Catalog.Application.Engine;

namespace Caligo.Catalog.Application.Abstractions;

public interface IMixtapeLookup
{
    Task<MixtapeTrack?> TrackAsync(int contentId, CancellationToken cancellationToken = default);
}
