# syntax=docker/dockerfile:1
# The DevTools web app as a container image (release.yml pushes it to ghcr.io/brxyxn/devtools).
#
#   docker build -t devtools .
#   docker run --rm -p 127.0.0.1:5024:8080 -v devtools-data:/data devtools    → http://localhost:5024
#
# DEV NOTE: a multi-stage build. The first stages have the SDK and Node to compile; only the last stage (the small
# ASP.NET runtime image plus the published files) becomes the image — like building a Go binary in golang:1.x and
# copying it into a distroless image.

ARG VERSION=0.0.0-local

FROM node:22-bookworm-slim AS node

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION
# `dotnet publish` runs Vite to bundle Monaco (DevTools.UI.csproj), so the SDK image needs Node and npm.
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=node /usr/local/lib/node_modules /usr/local/lib/node_modules
RUN ln -s /usr/local/lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm

WORKDIR /src
# global.json is left out on purpose: it pins the SDK feature band used locally and in CI (10.0.4xx), while the
# SDK image may carry another 10.0 band. The repo-wide build settings and package versions still apply.
COPY Directory.Build.props Directory.Packages.props ./
# Restore from the project files alone, so these layers stay cached until a dependency changes. Every project
# DevTools.Web references (directly or not) must be listed here and below, or the build cannot find it.
COPY src/DevTools.Core/DevTools.Core.csproj src/DevTools.Core/
COPY src/DevTools.Data/DevTools.Data.csproj src/DevTools.Data/
COPY src/DevTools.AI/DevTools.AI.csproj src/DevTools.AI/
COPY src/DevTools.UI/DevTools.UI.csproj src/DevTools.UI/package.json src/DevTools.UI/package-lock.json src/DevTools.UI/
COPY src/DevTools.Web/DevTools.Web.csproj src/DevTools.Web/
RUN dotnet restore src/DevTools.Web/DevTools.Web.csproj
RUN cd src/DevTools.UI && npm ci --no-audit --no-fund

COPY src/DevTools.Core/ src/DevTools.Core/
COPY src/DevTools.Data/ src/DevTools.Data/
COPY src/DevTools.AI/ src/DevTools.AI/
COPY src/DevTools.UI/ src/DevTools.UI/
COPY src/DevTools.Web/ src/DevTools.Web/
RUN dotnet publish src/DevTools.Web/DevTools.Web.csproj -c Release -o /app --no-restore -p:Version=$VERSION

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
# The .NET images set DOTNET_RUNNING_IN_CONTAINER=true, so DataPaths puts the database (and the Data Protection
# keys) in /data. Mount a volume there or every `docker run` starts empty. $APP_UID is the image's non-root user.
RUN mkdir /data && chown "$APP_UID" /data
VOLUME /data
COPY --from=build /app .
USER $APP_UID
# Inside the container Kestrel listens on every interface; keep it private by publishing the port on the host's
# loopback only (`-p 127.0.0.1:5024:8080`). appsettings.json's AllowedHosts accepts localhost / 127.0.0.1.
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "DevTools.Web.dll"]
