# Placemaker and Platter UI controls

Call `cs2_ping` after loading a city and refresh the MCP tool list. Each mod
requires its own active systems. The automatic [Platter lots](platter.md) tool
also requires the Placemaker adapter. Changes default to a preview. Review the
result before repeating a request with `dryRun=false`.

This reference maps the bindings declared by Placemaker 2.0.0
`PlacemakerUISystem` and Platter 1.7.0.0 `P_UISystem` on game build 1.7.0f1. The
tables cover 97 Placemaker triggers, 20 published values, 27 Platter bindings,
four Platter triggers and six Platter info panel entries. The inventory comes
from code inspection. It includes read-only values, equivalent workflows and
actions that remain in the game UI. A row groups related IDs. Names in the right
column are MCP actions unless a tool or field is specified.

## Placemaker editor

Use `cs2_placemaker_editor` to check `active`, `stage`, `primary`, `revision`
and the current selection. Use `cs2_placemaker_editor_action` with one `action`
and an `args` object. Start from the default game tool. For example, preview a
brush change while the editor is open.

```json
{
  "action": "brush",
  "args": { "shape": "round", "size": 12, "angle": 0 },
  "dryRun": true
}
```

| Native trigger                      | Editor action and arguments                                                               |
| ----------------------------------- | ----------------------------------------------------------------------------------------- |
| `toggleTool`, `close`               | `open` and `close`                                                                        |
| `setPanelCollapsed`, `setGuideOpen` | `panel` and `guide` with `on`                                                             |
| `goToStage`                         | `stage` with `area`, `design`, `review` or `manage`                                       |
| `primary`, `buildAndClose`          | Inspect `primary.kind` before `primary`, `buildAndClose` or `cancelBuild`                 |
| `acknowledgePermanent`              | `acknowledgePermanent` with `on` and explicit confirmation when enabling                  |
| `undo`, `redo`                      | `undo` and `redo` use the current editor history                                          |
| `setAreaMode`, `clearArea`          | `areaMode` with `draw`, `block`, `paint`, `blockPaint` or `perimeter`, and `clearArea`    |
| `setBrush`                          | `brush` with shape, size from 1 to 100 and angle from −360 to 360 degrees                 |
| `setBrushRules`, `resetBrushRules`  | `brushRules` with `rules`, or `resetBrushRules`                                           |
| `setSnapping`, `setSnapOption`      | `snapping` for all snaps or `snap` with an ID from `snapOptions`                          |
| `setView`, `setPreviewMode`         | `view` with `underground`, `markers` or `zoneGrid`. Use `preview` for `sketch` or `ghost` |
| `setSelectOver`, `setAnarchy`       | `selectOver` and `anarchy` depend on availability. Anarchy changes require confirmation   |
| `setKeepArea`, `setBuildUngrouped`  | `keepArea` and `ungrouped` with `on`                                                      |
| `locate`                            | `locate` with world `x`, `z`. The tool samples ground height                              |
| `setLegendVisible`, `resetLegend`   | `legend` with `id` and `visible`, or `resetLegend`                                        |
| `hoverLegend`, `hoverAudit`         | `hoverLegend` and `hoverAudit` with an item ID                                            |

Draw with `outline` using 3–64 world points, `selectBlock` at `x`, `z`, or
`paint` with up to 64 points within 512 m of the first. Check `planning` and
`stale` before submitting. Building, finishing an edit and cancellation require
the current `revision` and `confirm=true`. Recheck the editor and
`cs2_placemaker_job` after dispatch. A successful dispatch can still lead to
skipped pieces or failed construction.

### Recipes and steps

Use `cs2_placemaker_recipes` and `cs2_placemaker_types` to find IDs and valid
controls. In the editor, step paths start at `0`. The first child is `0/0`. For
a separate design, [preview a project](placemaker.md) without changing the open
editor.

| Native trigger                                            | Editor action or equivalent                                                                            |
| --------------------------------------------------------- | ------------------------------------------------------------------------------------------------------ |
| `selectRecipe`, `focusStep`                               | `recipe` with `id` and `focus` with `path`                                                             |
| `addLayer`, `removeStep`, `moveStep`                      | `addLayer`, `removeStep`, `moveStep` with `delta` of −1 or 1                                           |
| `setStepEnabled`, `setFeature`                            | `setStepEnabled` or `feature` with `on`                                                                |
| `setStepTarget`, `overrideRegion`                         | `target` and `overrideRegion`                                                                          |
| `setValue`, `previewValue`, `endPreview`                  | `setValue` and `previewValue` take `path`, `id`, `value`. Finish with `endPreview`                     |
| `resetStep`, `randomize`, `unlockValue`                   | `reset`, `randomize`, `unlock`. Use `refresh` to plan again                                            |
| `applyPreset`, `selectPreset`                             | `applyPreset` on a step or `selectPreset` for a layer                                                  |
| `startMarkers`, `setMarkerKind`, `clearMarkers`           | `startMarkers`, `markerKind`, `clearMarkers` with the supported kind                                   |
| `moveMarker`, `removeMarker`, `setMarkerCrosswalk`        | `moveMarker`, `removeMarker`, `crosswalk` use the marker index                                         |
| `setTouchKind`, `clearTouches`, `endMarkers`              | `touchKind`, `clearTouches`. Exit marker and touch modes separately with `endMarkers` and `endTouches` |
| `setParkStatsEnabled`, `setParkStatsKeepVanilla`          | `parkStats` and `parkVanilla` with `on`                                                                |
| `setParkStat`, `resetParkStat`                            | `parkStat` and `resetParkStat`. Read ranges and increments with `cs2_placemaker_options`               |
| `manageGroup`, `editGroup`                                | `manageGroup` and `editGroup` require a current `group` and `record`                                   |
| `renameGroup`, `stopWater`, `removeGroup`, `ungroupGroup` | `cs2_placemaker_group` with `rename`, `stopWater`, `remove` or `ungroup`                               |

At the area stage in perimeter mode, give `perimeterNode` a live node ID in
`args.record` using its index and version. For `placeMarker` or `touch`, select
a shape and the corresponding kind first, then supply `x` and `z`. Use
`addEntrance` for an entrance.

`cs2_placemaker_project` accepts up to 24 layer changes using `add`,
`configure`, `remove` or `feature`, 64 markers and 32 touches. Intersection
projects take one to six versioned road `picks` instead of points, markers or
touches. Check `allowChanges` before submitting projects.

Get group records with `cs2_placemaker_groups`. During `editGroup`, the original
members remain visible and the planner excludes them. This avoids a crash when
the native editor hides each member. Rebuilding a group via
`cs2_placemaker_group` with `edit` requires `confirmReplace=true` and can remove
the original before the new plan succeeds. After staged housing, check
`cs2_placemaker_sync_buildings` before reloading the city.

### Library and specialized panels

| Native trigger                                                 | MCP workflow and limits                                                                                                                |
| -------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------- |
| `savePreset`, `savePresetAs`, `saveRecipeAs`                   | `savePreset` needs a step `path` and existing `preset`. Supply a new `name` for either copy action                                     |
| `exportPresets`, `renamePreset`, `deletePreset`                | Use `exportPresets` for the library. Rename or delete by `layer` and `preset`. Overrides cannot be renamed                             |
| `deleteRecipe`, `saveAsDefault`                                | Delete a custom recipe by `id` or save the step at `path` as the default                                                               |
| `housePaletteCopy`, `housePaletteChange`, `housePaletteDelete` | `cs2_placemaker_palettes` exports definitions. `cs2_placemaker_save_palette` supports `copy`, `import` and `cleanup` of a session copy |
| `housePreview`                                                 | Supply `id`, `style`, `floors` from 1 to 4, `seed` from 1 to 1,000,000 and optional `design`                                           |
| `requestAssets`                                                | `requestAssets` takes the category in `id`. `cs2_placemaker_assets` searches the catalog directly                                      |
| `block`                                                        | Use `block` with `verb=pick` and a development block `id`. The `design` verb takes `args.design`                                       |
| `intersection`                                                 | `pickRoads` takes `args.picks`. Use `intersection` with `fitExits`, `hoverLeg`, `removeLeg` or `clear`                                 |
| `photo`                                                        | Use `photo` with `start`, `place`, `lines`, `aim`, `shoot`, `go` or `stop`. `place` takes `x` and `z`                                  |
| `openRoadPaint`                                                | `openRoadPaint` opens the road paint UI. `cs2_placemaker_studio` with `road` or `eraseRoad` targets up to 32 road IDs directly         |
| `studio`, `decals`                                             | Use `on` to select a panel. `cs2_placemaker_studio_panel` reads its state. `cs2_placemaker_edit_studio_panel` operates it              |

Library writes and preset export require the current `revision` and
`confirm=true` alongside `dryRun=false`. For independent library work,
`cs2_placemaker_design` supports `list` and `export` and
`cs2_placemaker_save_design` supports `save` and `import`. Its `cleanup` only
removes an unchanged copy created in this session.

For `block`, `intersection` and `photo`, put the verb in `args.verb`.

- Block edits include `taller`, `lower`, `redraw`, `swap`, `lock`, `design`,
  `reset` and `move`. Use `close` to dismiss the card. House preview and block
  designs take a map of string values such as `roofColor` or `porch`. House
  previews exclude `facade`.
- Pick roads with an intersection design in the area stage. Replacing existing
  picks requires confirmation. Read `panel=intersection` for leg IDs and use
  `args.id` to hover over or remove a leg.
- **Photo placement can alter terrain and construct objects.** Save first. Start
  photo mode before other verbs. The `go` verb takes a `layer` and an optional
  `preset`. The `place`, `go` and `shoot` verbs require the current revision and
  confirmation. The native folder launcher stays outside MCP.

### Studio and Decal Maker

Open the relevant tab first. Use `pick`, `arm`, `tool`, `brush`, `view` or
`previewView` on compatible panels. Studio also supports `previewBg`. Paint
changes via `set`, `reset` or `seed` need the current `expectedVersion` from
`cs2_placemaker_material`. Decal Maker supports `new`, `shape`, `cut`, `drawn`,
`duplicate`, `rename`, `saveNew` and `discard`. Confirm before discarding edits
or clearing a drawing.

- `cs2_placemaker_materials` returns library IDs and history stamps.
  `cs2_placemaker_edit_material` supports `create`, `clone`, `edit`, `import`
  and `cleanup`.
- `cs2_placemaker_studio` applies `polygon`, `stroke`, `erase`, `road`,
  `eraseRoad` and `decal`. Ground history uses `undo` and `redo`. Decal Maker
  has separate stamps for `undoDecal` and `redoDecal`.
- Add PNG or JPEG files via `cs2_placemaker_import_image` and check readiness in
  `cs2_placemaker_images`. Keep external pictures and generated PNGs with the
  library. See [Studio images](placemaker-images.md) for import limits and save
  portability.

### Outgrow and the painter

Read `cs2_placemaker_polish` first. The following actions use
`cs2_placemaker_edit_polish`. Saved looks and options can affect other cities.
Live stamping can update the selection when changing an editor value.

| Native trigger               | Action and scope                                                                                                         |
| ---------------------------- | ------------------------------------------------------------------------------------------------------------------------ |
| `togglePolish`               | `mode` selects `outgrow`, `painter` or `off`                                                                             |
| `polishTheme`, `polishKnob`  | `select` chooses a look and `knobs` changes the theme or numeric overrides                                               |
| `polishOption`, `polishLive` | `options` updates preferences and `live` controls automatic stamping                                                     |
| `polishZone`, `polishCity`   | `zone`, `kind` and `city` control defaults and growth events. Use `brush` and `lens` for picking and overlays            |
| `polishLook`                 | `copy`, `rename`, `reset`, `revert`, `save`, `saveAs`, `setting`, `color`, `delete`. Deletion requires `expectedVersion` |
| `polishStamp`                | `apply` or `remove` for a `selection`, `area`, `zone`, `kind` or `city`. Use `confirmMass=true` when required            |

Use `cs2_placemaker_lots` and `cs2_placemaker_outgrow` for individual building
IDs. The Outgrow actions `enable` and `disable` affect city visibility. `autoOn`
and `autoOff` affect new growth. Use `cs2_placemaker_zone_style` for one zone
override.

### Published values and UI events

Use `cs2_placemaker_editor` with the indicated `panel`. A panel may need to be
open before its data is available. Large panels have a 1 MiB response limit.

| Native binding                                         | Where to look                                                                                                      |
| ------------------------------------------------------ | ------------------------------------------------------------------------------------------------------------------ |
| `state`                                                | The default panel returns a summary. Use `ui` for the native model and `selection` for the entire ring and markers |
| `design`, `summary`, `managed`, `studio`, `decals`     | Same panel name                                                                                                    |
| `blockCard`, `sitePlan`, `carParks`                    | `block`, `site`, `parking`                                                                                         |
| `catalog`, `assets`                                    | Same panel names. Use the recipe, type and asset tools for filtered queries                                        |
| `housePalettes`, `housePreviews`                       | `palettes` and `housePreviews`                                                                                     |
| `outgrowProgress`                                      | Read `indicators`. Check the queue in `cs2_placemaker_polish` and the resulting lots                               |
| `intersectionFailure`, `roadToolActive`, `studioSlope` | Read `intersection` for failure coordinates. The `indicators` panel reports road tool status and slope             |
| `dismissedAnnouncements`, `dismissAnnouncement`        | `announcements` reads dismissal history. Use `dismissAnnouncement` with the notice `id`                            |
| `guideOffered`, `popupAction`, `popupHandled`          | Read `indicators`. Use `guideOffered` with the guide `id`, or `popupHandled` with the current popup action as `id` |
| `openLink`, `uiPerf`                                   | External links and developer timing logs stay outside MCP                                                          |

Marking a guide as offered and dismissing an announcement both require
confirmation and the current revision. Guide IDs are `first`, `zoning`,
`outgrow`, `studio`, `decals`, `roads` and `roadpaint`.

## Platter

Read `cs2_platter_controls` for `current`, `status`, `limits`, `zones` and
`hotkeys`. Pass settings in `changes` to `cs2_platter_set_controls`. Use
`cs2_platter_action` for a single explicit action. Choosing a parcel size or
pre-zone activates the game tool, so those changes require `activateTool=true`.
To leave the active Platter tool, submit `releaseTool=true` alone with
`dryRun=false`.

| Native binding or trigger                                                               | Control or action                                                                                                                        |
| --------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------- |
| `ENABLE_TOOL_BUTTONS`, `ENABLE_CREATE_FROM_ZONE`                                        | Check `enableToolButtons` and `enableCreateFromZone`                                                                                     |
| `ENABLE_SNAPPING_OPTIONS`, `TOOL_MODE`                                                  | Read `enableSnappingOptions`, `status.objectMode` and `toolMode`. Platter's mode switch only logs requests                               |
| `ZONE`, `CREATE_PARCEL_WITH_ZONE`                                                       | Set `preZone` by exact unlocked name or `None`. Use `createFromZone` from an active zoning tool                                          |
| `BLOCK_WIDTH`, `BLOCK_DEPTH`, `ADJUST_BLOCK_SIZE`                                       | Set absolute `width` and `depth` in 8 m cells. Use these in place of increment and decrement buttons                                     |
| `BLOCK_WIDTH_MIN`, `BLOCK_WIDTH_MAX`, `BLOCK_DEPTH_MIN`, `BLOCK_DEPTH_MAX`              | Read `limits`. Width is 1–8 and depth is 2–6                                                                                             |
| `BUILDING_COUNTS`, `BUILDING_COUNTS_BY_ZONE`                                            | `cs2_platter_sizes` with the relevant zone gives level-one counts by size                                                                |
| `ZONE_DATA`, `ASSET_PACK_DATA`, `ZONE_GROUP_DATA`                                       | Match `zoneData[].group` and `zoneData[].assetPacks` to the `entity` IDs in `zoneGroups` and `assetPacks`                                |
| `ALLOW_SPAWNING`                                                                        | `allowSpawning` updates all parcels. Check `status.spawnable` and `status.nonSpawnable`                                                  |
| `RENDER_PARCELS`, `SHOW_CONTOUR_LINES`, `SHOW_ZONES`                                    | `renderParcels`, `showContourLines`, `showZones`. The mod setting `enableOverlayForTools` controls tool overlays                         |
| `SNAP_MODES`                                                                            | `snapModes` replaces the set of `ZoneSide`, `RoadSide`, `ParcelEdge`, `ParcelFrontAlign`. An empty array disables snapping               |
| `SNAP_SPACING`, `MAX_SNAP_SPACING`                                                      | `setback` is 0–8 metres                                                                                                                  |
| `MODAL__FIRST_LAUNCH`, `MODAL_DISMISS`, `MODAL__CHANGELOG`                              | Inspect modal visibility. Use `showTutorial`, `dismissTutorial`, `showChangelog`, `dismissChangelog`                                     |
| `CURRENT_CHANGELOG_VERSION`, `LAST_VIEWED_CHANGELOG_VERSION`, `OPEN_LINK`               | Compare `status.currentChangelogVersion` and `status.lastViewedChangelogVersion`. Use `markChangelogRead`. External links stay in the UI |
| `INFOPANEL_PARCEL_DATA`, `INFOPANEL_PARCEL_DATA_BUILDING`, `INFOPANEL_PARCEL_DATA_ROAD` | `cs2_platter_parcels` reads actual size, zone cells, building and road links                                                             |
| `INFOPANEL_BUILDING_PARCEL_ENTITY`, `INFOPANEL_SELECT_PARCEL_ENTITY`                    | Use a current parcel ID and `selectParcel`                                                                                               |
| `INFOPANEL_PARCEL_RELOCATE`                                                             | `startRelocate` hands an empty parcel to the game's Move tool. Confirm in the game or cancel with `releaseTool`                          |

Platter delegates relocation to the game. The Move tool checks the destination
against the original parcel during its preview and apply frames. The bridge can
start and cancel this tool. It cannot submit a destination or rotation for an
existing parcel.

Use `cs2_platter_place` for individual parcels, `cs2_platter_edit` to rezone or
remove one empty lot and `cs2_platter_lots` for automatic
[roadside lots](platter.md). The size buttons `BLOCK_WIDTH_INCREASE`,
`BLOCK_WIDTH_DECREASE`, `BLOCK_DEPTH_INCREASE` and `BLOCK_DEPTH_DECREASE`
correspond to setting the desired dimensions directly.

**Both Platter maintenance actions affect the whole city.** Save first and use
the default game tool. A commit needs the exact `confirmation` and the complete
set of 1–128 current entity IDs from the preview.

- `removeAllParcels` requires `parcelIds`. It checks every parcel and rejects
  the request if any lot is occupied or unsafe to remove. It also removes the
  associated zoning blocks.
- `inspectOrphanIcons` lists ownerless icons. `removeOrphanIcons` requires
  `iconIds` and removes **all ownerless game icons**, including those from other
  mods. Their origin cannot be verified. A truncated list or temporary or
  deleted target blocks removal.

## Preferences and keyboard shortcuts

Use `cs2_placemaker_settings` with `list` for availability, limits and choices,
`export` for portable options, `backups` for saved native backups and
`exportStatus` for Studio export progress. `cs2_placemaker_set_settings` accepts
named changes or the visible scalar options from an export. Apply only after
reviewing the preview with `confirmGlobal=true` and `dryRun=false`.

| Section     | Preferences                                                                                                                          |
| ----------- | ------------------------------------------------------------------------------------------------------------------------------------ |
| `Main`      | Panel size, tooltips, preview style and detail, grid opacity, layout size and edge margin                                            |
| `AreaTools` | Brush stop rules, block paint exclusions, gap, reach, paint overlap, snap distance and smoothing                                     |
| `Building`  | Clearing, free mode, construction charges, service fees, park effects, parking economy and fees, selection and bulldoze confirmation |
| `Keys`      | Read the bindings or change a single shortcut with the tools below                                                                   |

Use `cs2_placemaker_maintenance` for `backup`, `importEverything`,
`exportStudio`, `restoreShippedPaints`, `resetBrushRules`, `resetKeys`,
`resetDefaults`, `resetStudioPaints` and `removeEverything`. Review the impact
and get explicit approval for global resets, restores or city removal.
Committing requires the latest matching preview ticket within 180 seconds, its
exact confirmation text and both global flags above.

For `importEverything`, get the exact `file` from `cs2_placemaker_settings` with
`action=backups`. A full restore includes hidden options and Outgrow city
settings. It takes a recovery backup, overwrites libraries and deletes missing
shared library files. Unlisted recipes remain. Use `cs2_placemaker_set_settings`
with `action=import` for the visible options alone. Check `action=exportStatus`
in the settings tool after exporting Studio. Native folder launchers and
developer popup tests remain outside MCP.

| Inspect and change                                      | Registered actions                                                                                                                                                                      |
| ------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `cs2_placemaker_bindings`, `cs2_placemaker_set_binding` | `ToggleTool`, `Primary`, `Undo`, `Redo`, `RedoAlt`                                                                                                                                      |
| `cs2_platter_bindings`, `cs2_platter_set_binding`       | `PlatterOpenPanel`, `PlatterToggleRender`, `PlatterToggleSpawn`, `PlatterDepthIncreaseAction`, `PlatterDepthDecreaseAction`, `PlatterWidthIncreaseAction`, `PlatterWidthDecreaseAction` |

Use `key` from the returned list. Omitted `modifiers` preserve the current
combination. An empty array removes modifiers. Valid modifiers are `ctrl`,
`shift` and `alt`. Use `reset=true` alone with the action to restore its factory
shortcut. The bridge checks for conflicts and verifies the live binding after a
change. These preferences can affect other cities. Scroll wheel gestures are
visible in Platter's hotkeys and stay read-only.
