# MovieListing

A local-only film catalog for Windows, built with Blazor Server and .NET 10. Point it at a folder of films, fetch details from OMDb, and browse a poster library with IMDb, parental-rating and other filters. Metadata is saved in a generic format that Jellyfin, Plex and Kodi can read.

## Motivation

MovieListing was created to address four practical needs:

1. **A searchable film library while travelling.** The application provides a personal film catalog that can be searched and filtered by rating, genre, year, runtime and other criteria, making it easy to choose a film from a large collection without browsing folders manually.
2. **Accurate coverage of local and foreign-language films.** Sri Lankan and Sinhala-language films are often poorly represented in international databases such as IMDb. MovieListing therefore supports country-specific sources, including films.lk, so these films can be matched, described and presented with the same detail as better-known titles.
3. **Metadata that travels with the film collection.** Metadata, posters and application state are stored inside each film folder in standard formats. When the collection is moved to an external drive or used on another computer, the information remains available and does not need to be fetched again.
4. **Content filtering beyond what IMDb provides.** IMDb does not offer filtering by nudity or violence. MovieListing records Parents Guide severity levels for these categories, allowing users to filter their library according to their own viewing preferences.

## What it does

- Organize films into named libraries from the left sidebar. Each library can hold one or more film folders, and **All films** shows everything across every library without repeating a physical film folder that belongs to multiple libraries. A folder can be added to more than one library, but not twice to the same library. Subfolders are scanned recursively; one film per folder is expected.
- **Scan & fetch info** finds films, matches them on OMDb and saves:
  - `movie.nfo` — Kodi NFO XML with title, plot, year, runtime, MPAA rating, IMDb rating/votes, genres, director, writers, cast, country and IMDb ID. Cast entries carry the character (`<role>`) when the source knows it.
  - `poster.jpg` (or `poster.png`) — the poster image.
  - `.movievault/movie.json` — MovieListing's own state: provider, timestamps, ownership hashes and backups.
- Filter by minimum IMDb rating, one or more US parental ratings (or Not rated / Unknown), genre, release year range and maximum runtime.
- Search by title or by people (directors, writers and cast). Matching people appear under the search box; choosing one shows their films with an active "Person" chip that can be combined with the other filters and cleared like any filter. Sort by title, IMDb rating, year, recently added or runtime. The poster grid loads more films automatically as you scroll.
- **People:** every fetched film's director, writers and cast are indexed as people, plus producers, composers, cinematographers and editors when TMDB supplies them. On a film page, every name in **Cast & crew** links to a person page (`/people/{id}`) listing all their films with role chips and counts (All films, Director, Writer, Cast, …), sort, and the usual poster grid; the film page's back link then returns to that person. Characters and billing order are kept when the source provides them (TMDB, or a NFO with `<role>`); OMDb supplies names only.
- Review uncertain matches instead of silently attaching the wrong film. **Fix match** searches OMDb, TMDB (with an optional API key or read access token) or films.lk (no key needed), accepts a film title, a bare IMDb ID or IMDb title URL, a TMDB movie ID or themoviedb.org movie link, or a films.lk film page link, shows posters, and links every result to its source page. This lets Sinhala films that are missing from IMDb/OMDb still be matched through TMDB or films.lk. When matching from films.lk, the dialog also has an optional **IMDb link or ID for this film** field: if set (or if the film already has an IMDb ID), the poster is taken from that IMDb title when IMDb has a poster, otherwise the films.lk poster is kept, while plot, cast and the other details stay from films.lk. The IMDb ID is saved in `movie.nfo`, and the film page then shows both **View on IMDb** and **View on films.lk**. **Refresh details** keeps using the saved IMDb ID for the poster while re-reading films.lk details. If OMDb has no record for a pasted IMDb ID or IMDb title URL, Fix match reads the details that IMDb has for that title (title, year, runtime, genres, director, writers, cast, country, language, rating and poster) and saves the match with IMDb as its source. OMDb short search records that omit a poster are checked against the full title record to fill in the artwork when available.
- Matches from TMDB or films.lk save their provider ID in `.movievault/movie.json` (TMDB also writes a standard `tmdb` unique ID into `movie.nfo`), so **Refresh details** keeps using the same source instead of searching OMDb again.
- If a poster URL is missing or returns an error such as 404, MovieListing retries with the film's primary IMDb image (when it has an IMDb ID), then falls back to films.lk for Sinhala films. films.lk posters are saved without their white films.lk footer strip. A missing IMDb rating/vote count is also filled from IMDb when OMDb returns `N/A`; refresh an already-saved film to backfill it.
- Existing `movie.nfo` or `poster.jpg` files are backed up to `.movievault/backups/<timestamp>/` before being replaced during a fetch, so nothing is deleted. Films from an earlier version still marked **Needs a file decision** are picked up on the next **Scan & fetch info**. Choosing **Use existing files** keeps the pre-existing files instead.
- **Play:** the film page has a **Play** button. In **Settings → Playback**, choose whether films play in MovieListing's built-in in-app player (default) or open in the default Windows player (Films & TV, VLC, or whatever is associated with the file type). In-app playback streams the file from disk with seeking and fullscreen. Browsers can play MP4 (H.264/AAC), WebM and some MOV/M4V files, so MKV, AVI, WMV, MPEG, TS and other containers open in the default Windows player automatically with a note explaining why. If in-app playback fails for a codec the browser can't decode (such as HEVC), the player dialog offers **Open in default Windows player**. A missing file shows an inline error suggesting a library rescan.
- **Watch trailer:** the film page has a **Watch trailer** button that plays the film's YouTube trailer in a dialog (with a *Watch on YouTube* link, or a *Search on YouTube* fallback when no trailer is found). Trailers come from TMDB: the trailer URL is saved in `movie.nfo` (`<trailer>`) and the catalog, and looked up on first click for films matched before trailers existed. When a TMDB key is configured, OMDb- and IMDb-matched films are also enriched by IMDb ID through TMDB on **Fix match** and every **Refresh details**/fetch: the trailer, TMDB ID, tagline and TMDB's richer credits (cast with characters and billing order, plus producer, composer, cinematographer and editor) are merged in, while OMDb stays the source for its own fields (title, plot, rating, poster). TMDB failures never fail the OMDb match.
- Refresh or re-fetch individual films from the detail page.
- Remove an individual film from MovieListing's index from its detail page. Removal applies to every library and leaves the folder, video, `movie.nfo`, poster and backups on disk untouched; the next library scan discovers the folder again.
- **Playlists:** create playlists from the left sidebar below **Libraries**, add films from a film's detail page with **Add to playlist** (one film can be in several playlists), and browse each playlist with the same poster grid, search, filters, sort, poster size and infinite scroll as a library. Remove a film from a playlist with the × on its poster; rename or delete the playlist from its page. Playlist membership is stored by film folder, so a film indexed in several libraries appears once and stays on the playlist if a rescan finds the folder again. Deleting a playlist never changes films, libraries or files on disk.

## Requirements

- Windows 10 or 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (the project also builds with a newer SDK that can target .NET 10)
- An OMDb API key: <https://www.omdbapi.com/apikey.aspx>
- Optional: a TMDB API key (v3) or API Read Access Token (v4) to use TMDB in Fix match, to look up trailers, and to enrich OMDb/IMDb matches with TMDB credits and the trailer: <https://www.themoviedb.org/settings/api>. films.lk in Fix match needs no key; without a TMDB key the trailer dialog offers a YouTube search link instead.
- To build the desktop host: the .NET MAUI Windows workload (`dotnet workload install maui-windows`). Running the published desktop app also requires the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (already present on Windows 11).

In-app playback streams video only to the player inside MovieListing (the web host serves it over its loopback address, and the desktop app answers it in-process). The web app listens only on `http://127.0.0.1:5187` and has no accounts or network sharing.

## Run

```powershell
dotnet run --project src\MovieListing.Server
```

Then open <http://127.0.0.1:5187>.

On first launch:

1. Open **Settings**, create a library (for example `Movies`), then add your film folder (for example `D:\Films`) to it, or use the suggested folder shown for this PC (`D:\Films` by default).
2. Paste your OMDb API key and select **Test key**, then **Save key**.
3. Return to **All films** or open your library from the left sidebar and select **Scan & fetch info**.

### Desktop app

```powershell
dotnet run --project src\MovieListing.Desktop
```

`MovieListing.Desktop` is a .NET MAUI Blazor Hybrid Windows app that reuses the same `MovieListing.UI` components and `MovieListing.Infrastructure` services as the web host. It needs no local web server or port; posters are served in-process through `BlazorWebView`'s web-resource interception.

By default it shares `catalog.db` and the DPAPI-protected OMDb key in `%LOCALAPPDATA%\MovieListing` with the web app, so libraries you already created appear in both. Avoid running a scan or fetch in both hosts at the same time. The desktop host also reads `MovieListing__DefaultLibraryPath` (default `D:\Films`), `MovieListing__AppDataDirectory` and `MovieListing__OmdbBaseUrl` from the environment.

## Releases

Pushing a version tag (for example `v1.0.0`) runs the `Release` GitHub Actions workflow, which tests the solution, publishes self-contained `win-x64` builds for both the web and desktop apps, uploads them as workflow artifacts, and attaches these zips to a GitHub Release:

- `MovieListing.Server-win-x64.zip` — extract and run `MovieListing.Server.exe`, then open <http://127.0.0.1:5187>.
- `MovieListing.Desktop-win-x64.zip` — extract and run `MovieListing.Desktop.exe`. No .NET install is needed; the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) is required. These builds are unsigned, so Windows SmartScreen may ask for confirmation on first launch.

```powershell
git tag v1.0.0
git push origin v1.0.0
```

You can also run the workflow manually from the repository's **Actions** tab without creating a tag first. Choose the semantic version bump (`patch`, `minor`, or `major`); the workflow reads the existing `v*` release tags, computes and pushes the next version, and creates the release. The first release starts at `v1.0.0`.

## Jellyfin and Plex

The files written to each film folder are deliberately standard:

| File | Purpose |
| --- | --- |
| `movie.nfo` | Kodi-format movie metadata. Local artwork is intentionally not referenced by path or URL. |
| `poster.jpg` / `poster.png` | Poster artwork picked up by both Jellyfin and Plex. |
| `.movievault/movie.json` | MovieListing-only ownership and state. Other servers ignore this folder. |

- **Jellyfin:** Add the film folder as a **Movies** library. Jellyfin reads local NFO metadata and `poster.jpg` automatically; local metadata has priority.
- **Plex:** Requires Plex Media Server **1.43.1 or newer**. Edit the Movies library and choose **Plex NFO Movie** as its agent, and enable local assets. The standard Plex Movie agent uses the local poster but ignores NFO text.

MovieListing handles existing files safely:

- It only replaces files it wrote itself and still match the recorded SHA-256 hash.
- A pre-existing `movie.nfo` or `poster.jpg` is moved to `.movievault/backups/<timestamp>/` automatically before it is replaced. Nothing is deleted.
- If an owned file is edited outside MovieListing, the next refresh backs up that edited copy before replacing it.
- **Use existing files** (on the film page) keeps pre-existing files untouched and imports what the existing NFO contains instead.

One film per folder is required. Category folders such as `D:\Films\Action` are just part of the path; genres come from OMDb, not folder names.

## Configuration

`src/MovieListing.Server/appsettings.json`:

```json
{
  "Urls": "http://127.0.0.1:5187",
  "MovieListing": {
    "DefaultLibraryPath": "D:\\Films",
    "OmdbBaseUrl": "https://www.omdbapi.com/"
  }
}
```

Settings can also be supplied with environment variables using double underscores, for example:

```powershell
$env:MovieListing__AppDataDirectory = 'D:\Somewhere\MovieListingData'
$env:MovieListing__DefaultLibraryPath = 'E:\Movies'
```

- **App data** defaults to `%LOCALAPPDATA%\MovieListing` and holds `catalog.db` (the SQLite index) and `settings.json` (the encrypted OMDb and TMDB keys and the playback setting).
- Existing catalogs are upgraded automatically on startup: folders already configured are moved into a default library named **Movies**, and new indexes allow folders to be shared between libraries. People and credits are added too and backfilled from each film's already-saved director, writer and cast names, so no re-fetch is needed; characters, billing order and extra crew roles arrive when a film is refreshed or matched with TMDB.
- API keys are encrypted with Windows DPAPI for the current Windows user.
- Library folders and the catalog index can be rebuilt from the files saved in film folders.

## Project layout

```text
src/
  MovieListing.Core/            Domain models, parser, matcher-independent contracts, UI-agnostic interfaces
  MovieListing.Infrastructure/  SQLite/EF Core, scanner, OMDb/TMDB/films.lk clients, NFO writer/reader, file ownership, job runner
  MovieListing.UI/              Razor Class Library: pages, shared components, styles, local fonts
  MovieListing.Server/          Blazor Web App host, poster endpoint, local settings
  MovieListing.Desktop/         .NET MAUI Blazor Hybrid Windows desktop host
tests/
  MovieListing.Tests/           Parser, matcher, NFO, file ownership and metadata pipeline tests
```

The UI and core services are kept separate from the hosts so both the web app and the .NET MAUI Blazor Hybrid Windows app reference `MovieListing.UI` and register the same services. Host-specific pieces are abstracted:

- `IPosterUrlProvider` — the web host streams `/posters/{id}`; the desktop host answers private `https://posters.movielisting.invalid/...` URLs in-process through `BlazorWebView.WebResourceRequested`.
- `IFileSystemService` — folder browsing and opening Explorer (the shared Windows implementation works in both hosts).
- `LibraryViewState` — scoped per browser circuit in the web host; singleton in the desktop host.
- `ISettingsService` / `MovieListingOptions` — app data paths can be redirected by any host.

## Tests

```powershell
dotnet test
```

The pipeline tests use temporary film folders, fake OMDb/TMDB/films.lk clients and an in-memory poster server. They never touch `D:\Films`.

## Notes and limits

- OMDb is the automatic scan/fetch provider; TMDB and films.lk are available as manual **Fix match** sources (and films.lk remains the poster fallback for Sinhala films when IMDb has no poster). Providers are queried over the network only for searches, details and poster downloads. An invalid or missing OMDb key is reported in Settings and in the scan summary.
- Metadata from TMDB and films.lk is saved in the same `movie.nfo` and `poster.jpg` format; when a provider has no IMDb ID, the NFO is written without an IMDb ID.
- OMDb supplies one poster per film. No backdrop/fanart is saved in the first version.
- People are merged across films and sources by normalized name (case, spacing and accents ignored). OMDb, IMDb and films.lk supply names only for director, writers and cast; TMDB adds characters, billing order, the full cast and key crew, stored in the catalog index (characters also go into the NFO).
- Folder availability is checked on every scan. An unavailable drive keeps its previous index entries instead of deleting them.
- Removing a library folder or deleting a library from Settings removes only MovieListing's index entries; files in the folder, including `.movievault`, stay on disk.
- A folder added to two different libraries is indexed once per library. Both entries point at the same film files on disk, so NFO/poster changes made through one are picked up by the other on the next scan.
