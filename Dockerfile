# Single-container build: the API serves the built frontend from wwwroot.

FROM node:24-alpine AS web
WORKDIR /src/frontend
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
COPY DeskRAG.sln global.json ./
COPY backend/DeskRAG.Api/DeskRAG.Api.csproj backend/DeskRAG.Api/
RUN dotnet restore backend/DeskRAG.Api/DeskRAG.Api.csproj
COPY backend/DeskRAG.Api/ backend/DeskRAG.Api/
RUN dotnet publish backend/DeskRAG.Api/DeskRAG.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=api /app ./
COPY --from=web /src/frontend/dist ./wwwroot
# Database and generated signing key live on a volume.
RUN mkdir -p /data && chown app:app /data
VOLUME /data
ENV ASPNETCORE_URLS=http://+:8080 \
    Storage__DatabasePath=/data/deskrag.db
USER app
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=3s --start-period=20s \
  CMD ["dotnet", "DeskRAG.Api.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DeskRAG.Api.dll"]
