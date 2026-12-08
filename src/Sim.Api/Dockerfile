# this is the base image ===================================================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 80
EXPOSE 443

# this is the build image  =================================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY . .
COPY ./appsettings.docker.json ./appsettings.json

WORKDIR "."
RUN dotnet build "Sim.Api.csproj" -c Release

# This is the publishing image ============================================================
FROM build AS publish
RUN dotnet publish "Sim.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

# This is the final image =================================================================
FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
# Run as the non-root user that the official dotnet images provide (uid 1654).
USER app
ENTRYPOINT ["dotnet", "Sim.Api.dll"]
