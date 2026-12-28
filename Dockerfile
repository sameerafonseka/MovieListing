# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy all sources before restore: the Web SDK only adds the internal Blazor static assets package
# (blazor.web.js) during restore when Razor files are present in the project.
COPY src/MovieListing.Core/ src/MovieListing.Core/
COPY src/MovieListing.Infrastructure/ src/MovieListing.Infrastructure/
COPY src/MovieListing.UI/ src/MovieListing.UI/
COPY src/MovieListing.Server/ src/MovieListing.Server/
RUN dotnet restore src/MovieListing.Server/MovieListing.Server.csproj
RUN dotnet publish src/MovieListing.Server/MovieListing.Server.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./

# /data holds catalog.db, settings.json and secret.key; /films and /data are mounted as volumes.
ENV MovieListing__AppDataDirectory=/data \
    MovieListing__DefaultLibraryPath=/films
EXPOSE 5187

# The app's appsettings.json binds loopback for local use; inside the container Kestrel must listen on all interfaces.
ENTRYPOINT ["dotnet", "MovieListing.Server.dll", "--urls", "http://0.0.0.0:5187"]
