# Jellyfin Webshare

A Jellyfin plugin for searching Webshare.cz and downloading selected video files
into a Jellyfin library folder.

## Build

Install the .NET 10 SDK and run `dotnet build -c Release` from this directory.
The project targets `net10.0` and references the Jellyfin 12.0.0 API packages.

## Setup

1. Create `/var/lib/jellyfin/webshare-downloads` on the Jellyfin server and give
   the Jellyfin service user permission to write there.
2. Add that folder to a Jellyfin library and run a library scan.
3. Configure the Webshare account and download settings in the plugin settings.

The default download folder is `/var/lib/jellyfin/webshare-downloads`.
Retention defaults to `0`, which keeps downloaded files indefinitely.
Concurrent downloads default to `2` (allowed range 1–16).

## Behavior

- Search runs from the fragment-based Webshare Search page in Jellyfin Web;
  `/Webshare/ui` remains a separate standalone HTML page.
- The search page is registered in the user section of Jellyfin's main menu.
- Each result has a **Download to library** action. Downloads run in the
  background, show byte progress, and can be cancelled while queued or
  transferring.
- Completed files are written to a temporary file first, then renamed into
  place. Partial files are removed after errors or cancellation.
- If a filename already exists, the Webshare identifier is appended to the
  filename; a numeric suffix handles any further collision.
- The plugin reports file changes to Jellyfin and waits up to 30 seconds for
  the new library item to appear. The UI then provides an **Open in library**
  link. If Jellyfin does not index the folder, the file remains downloaded and
  the UI explains the folder/library setting to check.
- Download jobs and their progress are held in memory and scoped to the
  Jellyfin user who started them. A Jellyfin restart clears job history, but
  does not remove completed files.
- A daily scheduled task deletes files older than the configured retention
  period and reports removals to Jellyfin. A retention value of `0` disables
  cleanup.

Webshare credentials and download URLs stay on the Jellyfin server. The search
API requires Jellyfin authentication; downloads are performed by the
server-side plugin client.

## Compatibility and status

Initial target: Jellyfin 12.x and Jellyfin Web. The source builds with the .NET
10 SDK. Runtime behavior, library indexing, cancellation, and scheduled cleanup
still need verification on the target Jellyfin server.

## Legal and service constraints

The plugin is only a client for content available to the user's Webshare
account. It does not provide media files or bypass Webshare access controls.
