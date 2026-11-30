FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/Paperless.REST/ src/Paperless.REST/
COPY src/Paperless.Contracts/ src/Paperless.Contracts/
COPY src/Paperless.Storage/ src/Paperless.Storage/
RUN dotnet publish src/Paperless.REST/Paperless.Api/Paperless.Api.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
ENTRYPOINT ["dotnet", "Paperless.Api.dll"]
