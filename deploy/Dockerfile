FROM node:24.22.1-bookworm-slim AS web
WORKDIR /src
COPY src/IncidentPrism.Web/package*.json ./
RUN npm ci --no-audit --no-fund
COPY src/IncidentPrism.Web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.301-noble AS build
WORKDIR /src
COPY global.json ./
COPY src/IncidentPrism.Application/*.csproj src/IncidentPrism.Application/
COPY src/IncidentPrism.Infrastructure/*.csproj src/IncidentPrism.Infrastructure/
COPY src/IncidentPrism.Api/*.csproj src/IncidentPrism.Api/
RUN dotnet restore src/IncidentPrism.Api
COPY src/IncidentPrism.Application/ src/IncidentPrism.Application/
COPY src/IncidentPrism.Infrastructure/ src/IncidentPrism.Infrastructure/
COPY src/IncidentPrism.Api/ src/IncidentPrism.Api/
RUN dotnet publish src/IncidentPrism.Api -c Release --no-restore -o /publish /p:UseAppHost=false
COPY --from=web /src/dist /publish/wwwroot

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble
ARG REVISION=local
LABEL org.opencontainers.image.title="IncidentPrism" org.opencontainers.image.revision=$REVISION
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir /keys && chown "$APP_UID" /keys && chmod 0700 /keys
ENV ASPNETCORE_HTTP_PORTS=8080
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "IncidentPrism.Api.dll"]
