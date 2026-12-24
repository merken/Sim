# this is the base image ===================================================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 8080

# this is the build image  =================================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY MyShop.csproj .
RUN dotnet restore
COPY . .

RUN dotnet publish "MyShop.csproj" -c Release -o /app/publish /p:UseAppHost=false

# this is the final image ============================================================
FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
# compose.yaml mounts a named volume here so the Data Protection key ring survives
# container recreation. Create it owned by the runtime user; a fresh volume would
# otherwise be root-owned and the app could not write keys to it.
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R app:app /home/app/.aspnet
# Run as the non-root user that the official dotnet images provide (uid 1654).
USER app
ENTRYPOINT ["dotnet", "MyShop.dll"]
