# Dependabot proposes updates of the pinned digests (.github/dependabot.yml).
# The SDK tag must satisfy global.json (10.0.301 or a later 10.0 feature band).
FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS build
WORKDIR /src
COPY global.json ./
COPY FactoryApp.Domain/FactoryApp.Domain.csproj FactoryApp.Domain/
COPY FactoryApp.Web/FactoryApp.Web.csproj FactoryApp.Web/
RUN dotnet restore FactoryApp.Web/FactoryApp.Web.csproj
COPY FactoryApp.Domain/ FactoryApp.Domain/
COPY FactoryApp.Web/ FactoryApp.Web/
RUN dotnet publish FactoryApp.Web/FactoryApp.Web.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
# The base image listens on 8080 (ASPNETCORE_HTTP_PORTS).
EXPOSE 8080
ENTRYPOINT ["dotnet", "FactoryApp.Web.dll"]
