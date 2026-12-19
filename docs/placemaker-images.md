# Placemaker Studio images

These tools require an active city with Placemaker. They were tested with
Placemaker 2.0.0 and Cities: Skylines II 1.7.0f1. Imports affect the player's
shared Studio library. Changes default to a preview. To commit, repeat the
request with `dryRun` set to false.

## Import a picture

Use `cs2_placemaker_import_image` with either `path` or `base64`.

- A path refers to a file on the MCP server, inside `CS2_MCP_IMAGE_DIR`. The
  directory defaults to the current user's `Pictures` folder. Both paths
  relative to that directory and absolute paths inside it work. On Linux with
  Proton the file can stay on Linux. Only its bytes cross the bridge.
- Base64 accepts standard padded base64 and PNG or JPEG data URIs.
- Use PNG or JPEG up to 16 MiB, 8192 pixels per side and 25 million pixels. The
  installed game must be able to decode the file. The bridge checks the image
  before saving it and uses a content-based name to reuse copies.

For example, preview a local file with the following input.

```json
{ "path": "paving/courtyard.png", "dryRun": true }
```

After importing, copy the returned `image` ID. `cs2_placemaker_images` lists
local and built-in images. Wait for `ready` before using one. Check this list
before retrying an interrupted import. Requests never fetch a URL.

## Paint and decals

Replace `IMAGE_ID` below with the exact returned ID. For the supported ranges,
call `cs2_placemaker_material` with `kind` or `layer` set to `picture`.

To turn a picture into repeatable ground paint, send this to
`cs2_placemaker_edit_material`.

```json
{
  "action": "create",
  "name": "Courtyard",
  "kind": "picture",
  "values": { "image": "IMAGE_ID", "sizeM": 6, "contrast": 10 }
}
```

Use the new material ID in `cs2_placemaker_studio` for a polygon or brush
stroke. Image paints also work as components of blends.

For a single decal, send this to `cs2_placemaker_studio`.

```json
{
  "action": "decal",
  "decal": "maker:picture/picture",
  "x": 100,
  "z": 200,
  "rotation": 25,
  "scale": 1,
  "makerSettings": { "image": "IMAGE_ID", "contrast": 50 }
}
```

Supported outlined Maker kinds also accept `maskPicture`. For
`maker:centerpiece/kaleidoscope` use `kaleidoImage`.

For a reusable layered decal, send this to `cs2_placemaker_edit_material`.

```json
{
  "action": "create",
  "name": "Courtyard mark",
  "kind": "decal",
  "layers": [
    { "kind": "picture", "values": { "image": "IMAGE_ID", "opacity": 80 } }
  ]
}
```

Place the resulting ID with the `decal` action. Placemaker 2 no longer redraws
legacy Studio decals after loading. For designs with picture layers the bridge
saves a transparent 512×512 color image and submits it through Decal Maker at
the nearest supported scale. The placed stamp flattens the layers and omits
their separate height and normal maps. Retain the source definition for edits.

Decal placement runs asynchronously. Check `makerBatch` in
`cs2_placemaker_materials` for completion, failures or dropped items. Use
`makerUndoStamp` and `makerRedoStamp` for undo and redo.

## Backup

Keep original files and generated PNGs in the game user directory under
`ModsData/Placemaker/~studio/images`. Export material definitions separately.
They reference the images by ID. A positive `cityCopyBytes` means a reduced copy
exists in the current city record. That copy can be absent or lower resolution,
and a Decal Maker stamp alone may not create one. Back up the library even when
using cloud saves.
