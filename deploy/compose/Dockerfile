# One build, four small runtime images. Build context is the repository root.
FROM node:24-alpine AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY db ./db
COPY src ./src
RUN --mount=type=cache,target=/root/.nuget/packages set -e; \
    for p in Api Worker ProviderSimulator Tools; do dotnet publish "src/$p" -c Release -o "/out/$p" -v q --nologo; done

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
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
