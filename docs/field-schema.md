# Field schema

The editor reads field hints from the config tools schema (`resources/SessionConfigJSONSchema.json`, JSON Schema draft 7).

- **Source:** `MSP_SCHEMA` (a file path inside the container, or an http(s) URL); empty = the copy built into the image.
  A broken `MSP_SCHEMA` falls back to the built-in copy. The server serves it at `GET /api/schema` (ETag, `X-Schema-Source`).
  A file is re-read when it changes, a URL at most once a minute; the browser reloads it on "refresh list" or a page reload.
- **Used for:** `enum` -> dropdown; `x-format: "color"` (or `format: "color"`) -> text + colour picker (alpha kept);
  `x-ui-widget: "checkbox"` on a number -> 0/1 checkbox; `pattern`, `minimum`, `maximum` -> red border, value not applied;
  `description` -> tooltip. Unknown keywords and unknown fields are ignored: the field is edited by its value type.
- **Read subset:** `properties`, `patternProperties`, `items` (also the tuple form), local `$ref`, `oneOf`/`anyOf` at the field itself.
- **Not used for:** the merge rules (C#, golden tests), and no validation of whole files (the config tools do that).
- **Shown:** `schema <hash>` under "refresh list"; hover for the source.

## Extra keywords (schema 2)
- `x-enum-labels`: display labels for a numeric `enum` (same order). A `""` enum value means "none".
- `x-reference: "layer"`: dropdown of the layer names of the config itself (`layer_name`s; in a generic `msp_config_generic_name`).
- `x-options-file`: dropdown fed by a line-delimited file in the data folder (`/app/data`, `GET /api/options/{name}`).
  Not a hard enum: a value that is not listed stays visible. On an array, put it on `items` (e.g. `layer_tags`).
- `x-ui-section` / `x-ui-after` / `x-ui-sections`: display sections and order (see below).
- `x-format: "url"` with a `pattern`; `type: "integer"` -> integer-only validation; `x-ui-widget: "checkbox"` on `enum [0,1]`.
- `x-overridable: true`: by design a region may give its own value for this field (and everything below it).
- `x-overridable-forced: true`: not by design, but regions override it in the data. The editor shows "should not be overridden"
  on such a value and allows changing or resetting it, not overriding it anew. Remove the flag once the data matches the generic.
- `x-as-whole: true`: the value is one unit (today the whole `layer_type` of a layer): its keys belong together, the same key
  means another thing in another region, so it is never voted or compared field by field. The editor compares the regions'
  versions as a whole (the "common value" warning with its Apply button), lists the entries of each region in the Region
  values column (an entry opens in a "Region files: <entry>" column) and shows override badges once for the unit, not per
  field. The config tools split command chooses the generic version as a whole (the most common whole value). Put the
  flag on the schema of the unit itself, and `x-overridable-forced` there too when regions override it.
- A field with neither flag is not overridden by a region: in a region file the editor shows the generic value read-only.
  The nearest flag wins; a flag counts for everything below the field.

## Editor behaviour of the extension keywords

- `x-options-file`: dropdown filled from `GET /api/options/{name}` (files in `MSP_DATA_DIR`).
- `x-reference: layer`: dropdown of the layer names in the open config (not yet in the Region values rows).
- `x-ui-section`: the section of a field; a title is shown above the first row of each section.
- `x-ui-after`: the sibling field this one is placed after (like SQL AFTER); without it, alphabetical within the section.
  A field with only `x-ui-after` takes the section of that field.
- `x-ui-first: true`: the field heads its section (before the alphabetical fields); chain others to it with `x-ui-after`.
- `x-ui-item-label`: on a list/object, the field of each item shown after its key in the list ("0  Bergen").
- `x-ui-sections` (on the object): section order; unlisted sections follow alphabetically, unsectioned fields come first.
- Objects without any `x-ui-*` keyword keep their document order.
- `type: integer`: text input rejects non-integers.
- `x-ui-label`: the label the old Unity editor showed; shown in a small font above the row, the field name stays.
- `x-reference: generic_layer`: dropdown of the layer names of the parent generics (a region layer's `msp_config_generic_name`).

## Validation and the dropdown
- On open, every value is checked against the schema: `enum`, `minimum`, `maximum` and `integer`. A finding is an error
  (red row, listed under Issues); errors block a save, warnings do not. A region is checked by its own file, other files
  by their merged result. Complete and legacy files are checked too, but stay read-only.
- A dropdown (enum, `x-reference`, `x-options-file`) is filterable: type to narrow, arrows move, Enter picks, Esc closes.
  A value that is not in the list is inserted at the top, so it stays visible and can be fixed.
- A field of the schema that the file lacks (e.g. `policy_type`) gets an "Add field <name>" entry in the row menu.
- `x-ui-label` / `x-ui-item-label` / `x-ui-first` are display hints only; they never change the saved JSON.

