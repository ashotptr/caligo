using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Music;

public static class MusicRights
{
    public static bool CanAdd(Caller caller) => caller.IsAuthenticated && (caller.IsAdministrator || caller.IsWriter);

    public static bool CanRemove(Caller caller) => caller.IsAuthenticated && caller.IsAdministrator;
}
