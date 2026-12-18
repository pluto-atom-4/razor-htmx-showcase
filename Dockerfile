# Dependabot proposes updates of the pinned digests (.github/dependabot.yml).
# The SDK tag must satisfy global.json (10.0.301 or a later 10.0 feature band).
FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
WORKDIR /src
COPY global.json ./
COPY FactoryApp.Domain/FactoryApp.Domain.csproj FactoryApp.Domain/
COPY FactoryApp.Web/FactoryApp.Web.csproj FactoryApp.Web/
RUN dotnet restore FactoryApp.Web/FactoryApp.Web.csproj
COPY FactoryApp.Domain/ FactoryApp.Domain/
COPY FactoryApp.Web/ FactoryApp.Web/
RUN dotnet publish FactoryApp.Web/FactoryApp.Web.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
# The base image listens on 8080 (ASPNETCORE_HTTP_PORTS).
EXPOSE 8080
ENTRYPOINT ["dotnet", "FactoryApp.Web.dll"]
