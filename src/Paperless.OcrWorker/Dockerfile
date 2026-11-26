FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/Paperless.OcrWorker/ src/Paperless.OcrWorker/
COPY src/Paperless.Contracts/ src/Paperless.Contracts/
RUN dotnet publish src/Paperless.OcrWorker/Paperless.OcrWorker.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "Paperless.OcrWorker.dll"]
