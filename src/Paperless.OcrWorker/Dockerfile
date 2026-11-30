FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/Paperless.REST/ src/Paperless.REST/
COPY src/Paperless.OcrWorker/ src/Paperless.OcrWorker/
COPY src/Paperless.Contracts/ src/Paperless.Contracts/
COPY src/Paperless.Storage/ src/Paperless.Storage/
RUN dotnet publish src/Paperless.OcrWorker/Paperless.OcrWorker.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0
RUN apt-get update \
    && apt-get install -y --no-install-recommends poppler-utils tesseract-ocr tesseract-ocr-eng tesseract-ocr-deu \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "Paperless.OcrWorker.dll"]
