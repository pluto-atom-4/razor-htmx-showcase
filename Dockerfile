# Dependabot proposes updates of the pinned digests (.github/dependabot.yml).
# The SDK tag must satisfy global.json (latestPatch stays inside one feature band).
FROM mcr.microsoft.com/dotnet/sdk:10.0.301@sha256:ea8bde36c11b6e7eec2656d0e59101d4462f6bd630730f2c8201ed0572b295d5 AS build
WORKDIR /src
COPY global.json ./
COPY FactoryApp.Domain/FactoryApp.Domain.csproj FactoryApp.Domain/
COPY FactoryApp.Web/FactoryApp.Web.csproj FactoryApp.Web/
RUN dotnet restore FactoryApp.Web/FactoryApp.Web.csproj
COPY FactoryApp.Domain/ FactoryApp.Domain/
COPY FactoryApp.Web/ FactoryApp.Web/
RUN dotnet publish FactoryApp.Web/FactoryApp.Web.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
# The base image listens on 8080 (ASPNETCORE_HTTP_PORTS).
EXPOSE 8080
ENTRYPOINT ["dotnet", "FactoryApp.Web.dll"]
