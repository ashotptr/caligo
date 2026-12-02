FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Directory.Packages.props ./
COPY src/caligo-vector/Caligo.Vector/Caligo.Vector.csproj                 src/caligo-vector/Caligo.Vector/
COPY src/caligo-vector/Caligo.Vector.Service/Caligo.Vector.Service.csproj src/caligo-vector/Caligo.Vector.Service/

RUN dotnet restore src/caligo-vector/Caligo.Vector.Service/Caligo.Vector.Service.csproj

COPY src/caligo-vector/ src/caligo-vector/

RUN dotnet publish src/caligo-vector/Caligo.Vector.Service/Caligo.Vector.Service.csproj -c Release -o /app/out --no-restore -m:1 -p:UseSharedCompilation=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

RUN apt-get update  && apt-get upgrade -y  && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/out ./

USER $APP_UID

ENTRYPOINT ["dotnet", "Caligo.Vector.Service.dll"]
