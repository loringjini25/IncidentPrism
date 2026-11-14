FROM node:24.22.1-bookworm-slim AS web
WORKDIR /src
COPY src/OpsPilot.Web/package*.json ./
RUN npm ci --no-audit --no-fund
COPY src/OpsPilot.Web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.301-noble AS build
WORKDIR /src
COPY global.json ./
COPY src/OpsPilot.Application/*.csproj src/OpsPilot.Application/
COPY src/OpsPilot.Infrastructure/*.csproj src/OpsPilot.Infrastructure/
COPY src/OpsPilot.Api/*.csproj src/OpsPilot.Api/
RUN dotnet restore src/OpsPilot.Api
COPY src/OpsPilot.Application/ src/OpsPilot.Application/
COPY src/OpsPilot.Infrastructure/ src/OpsPilot.Infrastructure/
COPY src/OpsPilot.Api/ src/OpsPilot.Api/
RUN dotnet publish src/OpsPilot.Api -c Release --no-restore -o /publish /p:UseAppHost=false
COPY --from=web /src/dist /publish/wwwroot

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble
ARG REVISION=local
LABEL org.opencontainers.image.title="OpsPilot AI" org.opencontainers.image.revision=$REVISION
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir /keys && chown "$APP_UID" /keys && chmod 0700 /keys
ENV ASPNETCORE_HTTP_PORTS=8080
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "OpsPilot.Api.dll"]
