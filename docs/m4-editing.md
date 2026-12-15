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

Not yet: lists, info properties, editing a generic (impact check), templates and the Scriban file (M4c); UI (M4b).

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
  number syntax (red border when invalid). Rows that cannot be edited, and all rows of a generic, show the plain value.
- The `⋮` button on a value row (hover, selected row, always on touch screens) opens a menu. Region rows: Reset to generic (not for
  values that come from the generic), Set NULL, Copy value, Paste value (after a copy). Generic rows: Copy value.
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
- **Not editable yet:** `restrictions`, and the layer-reference lists of the SEL settings (`shipping_lane_layers`, `port_layers`,
  `restriction_layer_exceptions`, `heatmap_settings`, `risk_heatmap_settings`): the merge rewrites their layer names, so
  editing them needs the name mapping. The layers list itself (add, remove, move a layer) is M5.
