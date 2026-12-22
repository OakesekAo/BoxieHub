# Read-only family audio integration

BoxieHub remains focused on Tonieboxes. Tower's family library owns cross-source
audio browsing, collections and USB/SD copying. This integration exposes existing
owned audio without copying it into another catalogue or changing Tonie content.

The integration is disabled until both settings are configured privately:

- `AudioCatalogue:OwnerId`: the explicitly selected BoxieHub account ID.
- `AudioCatalogue:Token`: a generated private bearer token of at least 32 characters.

Use a randomly generated token, not an account password. Store it in protected
runtime configuration/environment and in Tower's protected audio-source configuration.
Never place it in a browser, repository, URL, command-line argument or log.
Remove the settings or rotate the token to revoke integration access.

`GET /integration/audio?after=0` returns at most 200 metadata entries, an owner
scope and a continuation ID. It excludes other owners and non-audio media and
does not load audio blobs. `GET /integration/audio/{id}` requires the bearer token
and `If-Match: "<file-upload-guid-without-hyphens>"`. Replaced files return 412;
missing/foreign files return 404. Seekable storage supports HTTP range requests.
Neither route accepts browser cookies as integration authorization. Responses
are private and uncached. Existing account/listener authorization is unchanged.

Tower indexes metadata outside HTTP requests, stores references and obtains
audio on demand through this endpoint. Tower parents explicitly approve child
access; BoxieHub profile IDs and album unlocks are not mapped automatically.
This is an owner-authorized export to the separate family catalogue, with its
own family review rules. It is not a route into Tonie controls.

Database audio reads still use BoxieHub's existing byte-array storage. Metadata
browsing avoids those blobs, and Tower proxies in bounded chunks, but this does
not complete the separately agreed managed-storage improvement.

Regression boundaries: configuration fails closed; incorrect bearer credentials;
owner and audio-only metadata; no blob projection; revision preconditions;
private reads; and replacement invalidation. Tower's tests cover real connector
HTTP calls, child review/withdrawal, ranges, offline retention, owner changes and
redirect denial. No Tonie Cloud mutation is needed to validate this integration.
