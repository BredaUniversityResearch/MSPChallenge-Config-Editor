# Editor image: the Blazor client (static files) and the folder service in one container.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src ./src
RUN dotnet publish src/MspConfig.Web -c Release -o /out/web \
 && dotnet publish src/MspConfig.Server -c Release -o /out/server

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# The version written to metadata.editor_version on save (run.ps1 passes it; "dev" = keep what the file has)
ARG MSP_EDITOR_VERSION=dev
WORKDIR /app
COPY --from=build /out/server ./
COPY --from=build /out/web/wwwroot ./wwwroot
# Option lists for dropdowns (x-options-file in the schema), read only
COPY docker/data ./data
# Every sub folder of /data is a root; mount your config folder (or a parent of several) there.
ENV ASPNETCORE_URLS=http://+:8080 MSP_PARENT_DIR=/data MSP_DATA_DIR=/app/data MSP_EDITOR_VERSION=$MSP_EDITOR_VERSION
EXPOSE 8080
ENTRYPOINT ["dotnet", "MspConfig.Server.dll"]
