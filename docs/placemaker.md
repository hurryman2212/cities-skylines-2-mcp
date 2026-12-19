# Optional Placemaker tools

CS2MCP discovers Placemaker in the running city's mod manager and checks its
services in the current game world. There is no build dependency on Placemaker.
The integration was tested with Placemaker 2.0 and Cities: Skylines II 1.7.0f1.

After loading a city, call `cs2_ping` and check `placemaker`. Refresh the MCP
tool list if your client caches it. The server also checks periodically and
sends a tool list change notification. The bridge rechecks availability before
every operation.

See [mod controls](mod-controls.md) for the live editor, Outgrow, Studio,
keyboard shortcuts, settings and backups.

## Build a project

1. Find an ID with `cs2_placemaker_recipes`. Inspect its generator with
   `cs2_placemaker_types` to get area limits, controls, presets, compatible
   child layers and marker types. Use `cs2_placemaker_assets` for available
   prefab IDs.
2. Call `cs2_placemaker_project` with a recipe or generator type, a seed and
   polygon points in world metres. The following example previews a plaza. Use
   coordinates that fit your city.

   ```json
   {
     "recipe": "plaza",
     "seed": 3,
     "points": [
       { "x": 10, "z": 10 },
       { "x": 50, "z": 10 },
       { "x": 50, "z": 50 },
       { "x": 10, "z": 50 }
     ],
     "dryRun": true
   }
   ```

3. Review `plannedLayers`, `issues`, cost and clearing counts. A feature can be
   omitted when the site has no matching region. Place entrance markers on the
   boundary. Use returned `touchTargets` for manual changes such as an electric
   parking stall. Intersections use versioned road picks instead of a polygon.
4. Changes default to previews. Use `dryRun: false` to commit. Projects
   involving clearance, grading, water, staging, buildings, zoning, surface
   paint or networks also require `allowChanges: true`. Save first. New
   driveways can leave road segments split when removed. Staged buildings can
   survive group removal.
5. Check `cs2_placemaker_job` after submission. Wait for the final phase.
   Inspect audit counts, reasons and error positions. Placemaker can skip
   overlapping props or keep collisions. The audit counts physical pieces.
   Verify zoning separately with `cs2_zoning_cells`. If submission times out,
   check the job and group list before deciding whether to retry.
6. Inspect `cs2_placemaker_groups` for the current group and record IDs. Changes
   via `cs2_placemaker_group` require both. Regeneration removes the old group
   before validating its replacement. It needs `confirmReplace: true`.
   Ungrouping permanently detaches the pieces.

## Building generation and reloads

Some housing designs require a Windows Node.js runtime. Under Proton, Placemaker
can find `runtime/node.exe` next to its DLL or use a Windows executable on its
PATH. Install the runtime before starting the game. The bridge never downloads
it. A client machine's Node.js installation for the MCP server does not supply
this runtime to the game. The [Platter recipe](platter.md) also requires the
separate Platter mod.

After generating houses, use `cs2_placemaker_sync_buildings` to check the
current game's prefab index. Use `dryRun: false` to add missing saved IDs before
a same-session reload. This only adds verified mappings to existing prefabs. The
bridge attempts this for pending generated buildings before an MCP save. If a
city has already loaded with missing prefabs, preserve the original save and
reopen it after synchronizing. Keep the generated assets with the city.

## Decoration and editing

- Check `cs2_placemaker_lots` for lot IDs and Outgrow settings.
  `cs2_placemaker_outgrow` can stamp or restore selected lots. Visibility and
  automatic growth switches apply city-wide. Read `cs2_placemaker_options`
  before changing a zone's default via `cs2_placemaker_zone_style`. Park
  projects accept `parkStats`.
- Use `cs2_placemaker_materials` and `cs2_placemaker_studio` for ground, roads
  and decals. Check requested road expansion. Studio and Decal Maker have
  separate undo histories. Use the latest stamp for the matching history.
- Use `cs2_placemaker_design` and `cs2_placemaker_save_design` to edit a recipe
  copy or preset. `cs2_placemaker_palettes` and `cs2_placemaker_save_palette`
  handle house palettes. `cs2_placemaker_material` and
  `cs2_placemaker_edit_material` handle custom paints, blends and decal layers.
  Library edits can affect other cities.
- Exports return JSON for reimport. Transfer
  [external pictures](placemaker-images.md) separately. Retain custom decal
  definitions for future sessions. World-specific markers and manual touches
  belong in the project request.
