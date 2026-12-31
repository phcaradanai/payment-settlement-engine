# One build, four small runtime images. Build context is the repository root.
FROM node:26-alpine@sha256:5f34ae846dc28d3666d2929d94301a3cf79ca946c36f467525ee869dfb171e33 AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY db ./db
COPY src ./src
# For Linux only: otherwise the native libraries of every other system come along, unused, and with their vulnerabilities.
RUN --mount=type=cache,target=/root/.nuget/packages set -e; \
    for p in Api Worker ProviderSimulator Tools; do dotnet publish "src/$p" -c Release --os linux --no-self-contained -o "/out/$p" -v q --nologo; done

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9 AS runtime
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
