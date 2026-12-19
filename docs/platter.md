# Platter parcels

Call `cs2_ping` after loading a city. The bridge checks the live Platter mod,
parcel search system, prefab selector and zoning cache on the game thread. There
is no dependency on Platter at build time.

See [mod controls](mod-controls.md) for growth, overlays, snapping, parcel
selection, keyboard shortcuts and cleanup.

- `platter` enables parcel lookup, size checks, individual placement and edits.
- `platterLots` also requires Placemaker to recognize Platter. It enables
  automatic lots, the Platter recipe and the `usePlatter` zoning option.
- An inactive mod hides its tools. Even if a client caches an old tool list, the
  bridge checks the dependency again before it changes the city.

## Individual parcels

1. Use `cs2_platter_sizes` with an optional exact zone name to find compatible
   building counts. The call also reports Platter's current pre-zone.
2. Preview `cs2_platter_place` with a center (`x`, `z`), `width`, `depth` and
   optional `rotation` in degrees. Dimensions are in 8 m cells. The optional
   `zone` checks the player's current pre-zone. To use another zone without
   changing the player's settings, place the parcel and edit it by ID.
3. Check the preview and set `dryRun` to false to submit. The game checks
   terrain and collisions during placement. Read `cs2_platter_parcels` after
   placement for the actual cells, road connection and linked building. Use
   `parcel` or `road` IDs, an `x`, `z` center and radius, or a polygon of
   `points`. Refresh IDs after loading another save.
4. Use `cs2_platter_edit` with the current `parcel` ID and `action` set to
   `zone` or `remove`. The zone name `None` clears the zoning and preserves the
   parcel. Edits require an empty parcel and default to previews. The bridge
   rejects stale IDs and checks the result after application.

## Lots along roads

`cs2_platter_lots` uses Placemaker to lay out lots along existing surface roads.
Choose vacant land in your city. This example previews two zone types.

```json
{
  "points": [
    { "x": 0, "z": 0 },
    { "x": 120, "z": 0 },
    { "x": 120, "z": 80 },
    { "x": 0, "z": 80 }
  ],
  "preset": "rows",
  "zones": [
    { "zone": "residentialLow", "share": 75 },
    { "zone": "commercialLow", "share": 25 }
  ],
  "pattern": "even",
  "fillGaps": true,
  "seed": 47,
  "dryRun": true
}
```

Choose up to three slots. Use `zoneAsset` for a specific installed zone such as
`JP Residential Low`. The available presets are `standard`, `rows`, `spaced` and
`mainStreet`. In `cs2_placemaker_project`, the equivalent entry points are the
`platter` recipe and supported zoning recipes with `settings.usePlatter`
enabled.

Check `platter.errors`, `platter.lots`, `platter.cellCount`, terrain and
clearing warnings. Details are limited to the first 64 lots. Save before
applying. Platter uses independent parcels, which can overwrite zoning and
persist after group removal. Use `allowChanges: true` and `dryRun: false` to
commit. Poll `cs2_placemaker_job` until it finishes, then use the same polygon
with `cs2_platter_parcels` to verify the result. A placed parcel does not
guarantee a building will grow.
