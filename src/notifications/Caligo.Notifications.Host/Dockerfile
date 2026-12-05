FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Directory.Packages.props ./
COPY src/notifications/Caligo.Notifications.Host/Caligo.Notifications.Host.csproj src/notifications/Caligo.Notifications.Host/
COPY src/notifications/Caligo.Notifications.Core/Caligo.Notifications.Core.csproj src/notifications/Caligo.Notifications.Core/
COPY src/shared/Caligo.Contracts/Caligo.Contracts.csproj                          src/shared/Caligo.Contracts/

COPY src/shared/Caligo.Observability/Caligo.Observability.csproj                        src/shared/Caligo.Observability/

RUN dotnet restore src/notifications/Caligo.Notifications.Host/Caligo.Notifications.Host.csproj

COPY src/shared/ src/shared/
COPY src/notifications/ src/notifications/

RUN dotnet publish src/notifications/Caligo.Notifications.Host/Caligo.Notifications.Host.csproj -c Release -o /app/out --no-restore -m:1 -p:UseSharedCompilation=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

ARG OS_REFRESH
RUN apt-get update  && apt-get upgrade -y  && apt-get install --no-install-recommends -y curl  && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/out ./

USER $APP_UID

ENTRYPOINT ["dotnet", "Caligo.Notifications.Host.dll"]
