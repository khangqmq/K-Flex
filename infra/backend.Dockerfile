FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY apps/backend/ ./
RUN dotnet restore Netflix.slnx
RUN dotnet publish src/Api/Api.csproj -c Release --no-restore -o /out/api \
    && dotnet publish src/Worker/Worker.csproj -c Release --no-restore -o /out/worker

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=build /out/api ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Netflix.Api.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS worker
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out/worker ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Netflix.Worker.dll"]
