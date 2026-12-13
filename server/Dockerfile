FROM node:24-alpine AS web
WORKDIR /src/web
COPY web/package*.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
COPY server/Api.csproj server/packages.lock.json server/
RUN dotnet restore server/Api.csproj --locked-mode
COPY server/ server/
RUN dotnet publish server/Api.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=api /out .
COPY --from=web /src/web/dist ./wwwroot
RUN mkdir -p private-photos private-keys && chown -R app:app /app
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet","Api.dll"]
