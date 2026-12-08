# Staff web app + API (src/Tuisyen.Api) only. The browser demo (src/Tuisyen.Demo) is not in this image.
# Build:  docker compose build      (see compose.yaml and README "Run with Docker")

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore first, from the project files only, so code changes do not redo the package download.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Tuisyen.Core/Tuisyen.Core.csproj src/Tuisyen.Core/
COPY src/Tuisyen.Api/Tuisyen.Api.csproj src/Tuisyen.Api/
RUN dotnet restore src/Tuisyen.Api/Tuisyen.Api.csproj
COPY src/Tuisyen.Core/ src/Tuisyen.Core/
COPY src/Tuisyen.Api/ src/Tuisyen.Api/
RUN dotnet publish src/Tuisyen.Api/Tuisyen.Api.csproj -c Release --no-restore -o /out

# The regular ASP.NET Core image carries ICU, which the EN / BM / 中文 date and day names need.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
# Sign-in and antiforgery cookies are protected with keys kept here; compose puts a volume on it
# so staff stay signed in when the container is recreated.
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R app:app /home/app/.aspnet
COPY --from=build /out .
# Not root: the image's built-in "app" user.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Tuisyen.Api.dll"]
