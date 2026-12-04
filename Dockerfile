FROM node:24.18.0-bookworm-slim AS frontend
WORKDIR /src
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY frontend/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS backend
WORKDIR /src
COPY global.json ./
COPY backend/Directory.Build.props backend/Directory.Packages.props backend/
COPY backend/src/InvoiceFlow.Domain/InvoiceFlow.Domain.csproj backend/src/InvoiceFlow.Domain/packages.lock.json backend/src/InvoiceFlow.Domain/
COPY backend/src/InvoiceFlow.Application/InvoiceFlow.Application.csproj backend/src/InvoiceFlow.Application/packages.lock.json backend/src/InvoiceFlow.Application/
COPY backend/src/InvoiceFlow.Infrastructure/InvoiceFlow.Infrastructure.csproj backend/src/InvoiceFlow.Infrastructure/packages.lock.json backend/src/InvoiceFlow.Infrastructure/
COPY backend/src/InvoiceFlow.Api/InvoiceFlow.Api.csproj backend/src/InvoiceFlow.Api/packages.lock.json backend/src/InvoiceFlow.Api/
RUN dotnet restore backend/src/InvoiceFlow.Api/InvoiceFlow.Api.csproj --locked-mode
COPY docs/extraction.schema.json docs/
COPY backend/src/ backend/src/
RUN dotnet publish backend/src/InvoiceFlow.Api/InvoiceFlow.Api.csproj -c Release --no-restore -o /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15
WORKDIR /app
RUN mkdir -p /app/data/keys /app/data/documents && chown -R "$APP_UID" /app/data
COPY --from=backend /publish/ ./
COPY --from=frontend /src/dist/ ./wwwroot/
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "InvoiceFlow.Api.dll"]
