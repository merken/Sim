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
# Run as the non-root user that the official dotnet images provide (uid 1654).
USER app
ENTRYPOINT ["dotnet", "MyShop.dll"]
