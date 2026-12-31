# One build, four small runtime images. Build context is the repository root.
FROM node:24-alpine@sha256:deb5d6677935319519001805859a80efb24b45a7e9e291f574809f3b938eba6f AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY db ./db
COPY src ./src
# For Linux only: otherwise the native libraries of every other system come along, unused, and with their vulnerabilities.
RUN --mount=type=cache,target=/root/.nuget/packages set -e; \
    for p in Api Worker ProviderSimulator Tools; do dotnet publish "src/$p" -c Release --os linux --no-self-contained -o "/out/$p" -v q --nologo; done

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 DOTNET_EnableDiagnostics=0
USER $APP_UID

FROM runtime AS api
COPY --from=build /out/Api ./
COPY --from=web /web/dist ./wwwroot
ENTRYPOINT ["dotnet", "Pse.Api.dll"]

FROM runtime AS worker
COPY --from=build /out/Worker ./
ENTRYPOINT ["dotnet", "Pse.Worker.dll"]

FROM runtime AS provider
COPY --from=build /out/ProviderSimulator ./
ENTRYPOINT ["dotnet", "Pse.ProviderSimulator.dll"]

FROM runtime AS tools
COPY --from=build /out/Tools ./
ENTRYPOINT ["dotnet", "Pse.Tools.dll"]
