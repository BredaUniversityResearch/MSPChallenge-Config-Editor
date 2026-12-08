# M2: folder store, folder service and tree

Decision **D18** (8 December): the editor is distributed as Docker images (Docker Hub), started by an install script
that asks where the configs are. The same UI can read folders three ways; they all sit behind `IConfigStore`
(paths relative to a root, `/` separated, only `*.json` and `*.json.scriban`).

| Store | Where | Runs | Writes |
|---|---|---|---|
| `HttpConfigStore` | server folders (volume mappings) | browser, talking to the folder service | yes, atomic, time checked |
| `FileSystemAccessStore` | a folder picked in the browser (Chrome, Edge) | browser only | yes |
| `MemoryConfigStore` | tests, later the upload fallback (M6) | anywhere | optional |

`DirectoryConfigStore` is the server side of the first one. The merge and all editor logic stay in the browser
(WebAssembly); the container only serves files.

## Folder service (`MspConfig.Server`)

One container serves the Blazor client (static files in `wwwroot`) and the API:

| Call | Meaning |
|---|---|
| `GET /api/roots` | `[{id, name, canWrite}]`, read again on every call |
| `GET /api/roots/{id}/files` | recursive listing `[{path, size, lastModified}]` (Unix ms) |
| `GET /api/roots/{id}/file?path=` | bytes; 404 when missing |
| `GET /api/roots/{id}/mtime?path=` | last modified, Unix ms |
| `PUT /api/roots/{id}/file?path=&expected=` | replace; 409 + `Conflict` when `expected` differs from the file's time |
| `POST /api/roots/{id}/file?path=` | create; 409 + `Exists` when already there |

Roots come from the environment:

- `MSP_PARENT_DIR` (default `/data` in the image): **every sub folder is a root**. Add a folder under the mounted parent and
  it appears after "refresh list", no restart.
- `MSP_ROOTS`: `name=/path;name2=/path2` for explicit folders.
- `MSP_READ_ONLY=true`: no root is writable.

Safety: paths are normalised and must stay inside the root; `..`, rooted paths, `:` and other file types are refused;
symbolic links are neither listed nor followed. There is **no login**. The compose file binds to `127.0.0.1`; do not
expose the port on a network without adding authentication. Writes go to a temp file in the same folder and are moved
over the target (readers never see half a file). The time check and the move are not one atomic step, so two writers in
the same millisecond window can still race; that is acceptable for this tool.

Docker cannot add a bind mount to a running container. Mount a **parent** folder at `/data` and use sub folders, or change
the mapping and run `docker compose up -d` again (only the editor container is recreated).

## Documents (`MspConfig.Core.Documents`)

- `ConfigSet`: one listing, then lazy classification by content (first 64 KB must contain `metadata` and `datamodel`,
  otherwise a large file is "other" without a full parse; files over 8 MB are listed, not classified).
- `FileEntry`: kind (`Generic`, `Region`, `Complete`, `Legacy`, `Other`), status (`Pending`, `Done`, `Invalid`,
  `TooLarge`), message, `Parent`, `HasScribanFields`, `HasSidecar`, `IsTemplate`.
- Duplicate names (`Duplicates`, `IsDuplicate`), `UsedBy(generic)` (direct and through child generics),
  `LoadWithParentsAsync` (the file plus its chain, ready for `ParentChain.PoolOf`; used from M3).
- `ConfigTree`: folders first, then files, sorted without case.

## UI (`MspConfig.Editor.UI`, `MspConfig.Web`)

Tree with kind badges (generic, region, complete, old format, other, invalid, template, duplicate name), a details panel
(parent found / missing / ambiguous, "used by" for generics), background classification with a progress counter, several
roots open at once. `fsa.js` wraps the File System Access API; handles never leave it.

Not in M2: opening a single file and then asking for its folder (design 5.3); the server roots and the browser folder
cover it for now. Everything is read only until M4.

## Manual test (browser, Chrome or Edge)

Build and start: `MSP_CONFIG_DIR=<folder with configs> docker compose up --build`, then open http://localhost:8080.
Without Docker: publish `src/MspConfig.Web` into `src/MspConfig.Server/wwwroot`, then
`MSP_PARENT_DIR=<parent> dotnet run --project src/MspConfig.Server`.

1. **Server folders**: the left panel lists your sub folders under "Server folders"; click one. The tree appears at once,
   badges fill in while "classifying n / m" counts up. The page stays usable.
2. **Split folder**: a region shows *region*, its generic *generic*; select the region: parent "found". Select the generic:
   "Used by" lists the regions.
3. **Legacy and template**: a legacy file shows *old format* with the note in the details; a template shows *template*
   (+ *sidecar* when its `.json.scriban` is there).
4. **Invalid and other**: a broken JSON file shows *invalid* with line and column; a JSON without `metadata`/`datamodel`
   is greyed *other*.
5. **Duplicates**: copy a generic to another sub folder; both get *duplicate name* and the folder shows the warning.
6. **Size**: open the folder with about 340 files; the tree must appear within a second or two and not freeze.
7. **Browser folder** (Chrome/Edge): "Open folder…", pick the same folder; same result, labelled `browser:`.
8. **Roots refresh**: create a new folder under the mounted parent, press "refresh list": it appears.
9. **Failure**: stop the container and press "refresh list": the server list disappears, browser folders still work.
