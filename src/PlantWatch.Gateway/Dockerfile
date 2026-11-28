# Multi-stage build for the PlantWatch API gateway (YARP).
#
# The build context is the repository root (see docker-compose.yml) so that the shared
# Directory.Build.props applies. The gateway references no other project in the solution.

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/PlantWatch.Gateway/PlantWatch.Gateway.csproj src/PlantWatch.Gateway/

RUN dotnet restore src/PlantWatch.Gateway/PlantWatch.Gateway.csproj

COPY src/PlantWatch.Gateway/ src/PlantWatch.Gateway/

RUN dotnet publish src/PlantWatch.Gateway/PlantWatch.Gateway.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app

# Same reason as the API image: the runtime image has no HTTP client for the health check.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

USER $APP_UID

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=build /app/publish ./

ENTRYPOINT ["dotnet", "PlantWatch.Gateway.dll"]
