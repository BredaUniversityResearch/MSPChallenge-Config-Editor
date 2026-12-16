# M4a: edit engine and save (Core, no UI yet)

`MspConfig.Core/Editing`:

- `EditSession.Open(opened)`: editing state of one region (needs a resolved parent chain). `Set`, `SetNone`, `Reset`,
  `Undo`, `Redo`, `Dirty`, `ChangedPaths()`. After every command the region is merged and labelled again (`Opened`).
- Paths are view paths ("datamodel/meta/0/layer_geotype"). Editable now: single values (text, number, bool, null)
  that are not inside lists or `layer_info_properties`, and not in `metadata`. `WhyNotEditable(path)` says why not.
- Typing the inherited value removes the override instead (R-EDIT-3, never for the always-region layer keys).
- Missing objects are created on the way; after a reset, objects that became empty are removed when the generic has an
  object there (never a layer entry, never the top level).
- Every change is a list of `KeyOp`s, so undo puts a key back at its old position.
- `ConfigSaver.SaveAsync(session, set, overwrite)`: errors block; the file must be unchanged on disk (else `Conflict`,
  `overwrite` forces); values equal to the generic are removed (`RemovedPaths`, also a command, so it can be undone);
  metadata stamped (`date_modified`, `editor_version`, `data_model_hash`, `errors`); written atomically; read back and
  compared (`VerificationFailed`); the file entry gets the new modified time.

Not yet: lists, info properties, editing a generic (impact check), the Scriban files of generics and regions, written on save (M4c-3, design 8B); UI (M4b).

## M4b: the UI

- Edit bar in the file header: Undo, Redo (titles show the command), Save…, "unsaved" badge. Shown only for regions with a resolved
  parent chain in a writable folder; otherwise the columns stay read only.
- Value editor under the columns: follows the selected row. String, number (JSON number syntax) or bool input; Apply (Enter),
  Reset (back to the generic), Set NULL. Non-editable rows show the reason.
- Save…: lists the changed paths and the region values removed because they equal the generic; then Save. Conflict offers Overwrite,
  errors block (see Issues).
- Opening another file with unsaved changes asks: Save and open, Discard and open, Cancel. Closing the tab asks via `beforeunload`.
- Columns are rebuilt after every command (`ColumnState.Rebind`), keeping the selection and the filters.

### Inline editing (replaces the footer editor)

- Single values of a region show an input in the row (checkbox for booleans); Enter or leaving the field applies. Numbers use JSON
  number syntax (red border when invalid). Rows that cannot be edited show the plain value.
- The `⋮` button on a value row (hover, selected row, always on touch screens) opens a menu. Region rows: Reset to generic (not for
  values that come from the generic), Set NULL, Copy value, Paste value (after a copy). Generic rows: Set NULL, Copy value, Paste value (no reset: a generic has nothing to reset to).
- The footer only shows the path of the selected row.

## M4c-1: lists and layer info properties

- **Lists** (in a region): a list is replaced as a whole by the region (rule 2), so the first change inside one copies the generic's
  list into the region (copy on write) and the change is made in that copy. The outermost list on the path is the unit; the
  `dependencies` set is one unit. Values inside a list are edited inline like any other value; the `⋮` menu of a list has
  *Add item* (copies the last item; plain values start empty) and *Reset list to generic*; an item has *Duplicate*, *Move up/down*,
  *Remove*. When the list ends up equal to the generic's it is removed from the region again (R-EDIT-3). Each change is one undo step.
- **Layer info properties** are merged by `property_name`: setting a field writes only that field to the region's item (created when
  needed); typing the generic's value, or *Reset*, removes the field again and an item that only names a generic property is dropped.
  *Add property…* (on the list) adds a region-only property as a copy of the layer's last one; *Remove property* works for those only.
- **Not editable yet:** the layer-reference lists of the SEL settings (`shipping_lane_layers`, `port_layers`,
  `restriction_layer_exceptions`, `heatmap_settings`, `risk_heatmap_settings`): the merge rewrites their layer names, so
  editing them needs the name mapping. The layers list itself (add, remove, move a layer) is M5.

## Restrictions

- A restriction is an object; the view groups the entries of the final config under `startlayer|endlayer` (generic entries first,
  then the file's own, groups in order of first appearance). That is why they are not listed in file order, and why a new
  entry shows up in the group of its two layers.
- A file edits **its own** entries: their fields are inline inputs (layer names are dropdowns, `type` and `sort` enums). An entry of the
  generic is read-only in a region (the row says so); a generic without parent edits all of them.
- `⋮` menu: *Add restriction* (on `restrictions` or a group: a copy of the group's last entry, or a new one between the first layers),
  *Duplicate restriction* (also for a generic entry: the copy is the region's own), *Remove restriction* (own entries only).
  No move: the position follows from the layers.
- Every change rewrites the file's restrictions object, regrouped under the keys of its entries. Changing `startlayer` or `endlayer`
  moves the entry to another group, so the selected row jumps with it. An entry is found again as the k-th own entry of its group.

## M4c-2: editing a generic

- A **generic without parent** gets an edit session like a region (a generic with a parent, a complete config and a template stay read only). Its pool
  is empty, so every value is its own: values are written as typed, there is no *Reset*, and lists (also the layer info properties
  and the SEL layer references) are plain lists: add, duplicate, move, remove. Same inline inputs, schema controls and undo/redo.
- **Impact check.** The save panel of a generic merges every region that uses it with the old and the new generic and lists, per
  region: the number of final values that change (first five paths), new merge warnings, and a merge error. A region that can no
  longer be merged (for example a layer it refers to was renamed) **blocks** the save; the rest is shown, not blocking. Generics
  below it are counted but not compared; regions outside the open folder cannot be checked. `ConfigSaver` runs the same check
  itself when no report is given, so a save path without the panel is covered too.
- The save writes only the generic file (metadata stamped, verified by reading back). Regions are not touched; an override that now
  equals the generic is removed when that region is saved.
- After a save the "changes" list counts from what is on disk now (it counted from the moment of opening before).
- **Not yet:** add or remove a generic layer and the `layer_names` map (with M5, together with *add layer* for regions); renaming a
  generic layer rewrites regions (phase 2). The "Region values" column is rebuilt when the generic is opened again.

## Region values: editing a region value from the generic

- The "Region values" column of a generic (one row per region at the selected field) has an inline input per row when the folder can
  be written. Inherited rows can be set too (that creates an override in the region). Objects and lists still link to the region.
- A typed value is not written at once: the row shows **Save to X.json** / **Discard** (a second Enter in the field saves; clicking
  anywhere else discards). One value waits at a time. Typing the generic's value removes the region's override.
- The save (`RegionQuickEdit`) opens the region with its parents, applies the one change and saves it with the normal checks
  (errors block, file-changed check, atomic write, read-back). Only that value is touched: no pruning of other values, and the
  generic's own unsaved changes are not involved. The column is refreshed from the override cache (only that region is read again).
- The confirmation ("Saved to X.json.") stays until closed or replaced, with **Undo** as long as the last write to that file is ours:
  Undo only keeps the recorded change (not the file) and the file's modified time after our write; it is refused when the file changed
  since, and it is dropped by the next region write or when another file is opened.
