# Field schema

The editor reads field hints from the config tools schema (`resources/SessionConfigJSONSchema.json`, JSON Schema draft 7).

- **Source:** `MSP_SCHEMA` (a file path inside the container, or an http(s) URL); empty = the copy built into the image.
  A broken `MSP_SCHEMA` falls back to the built-in copy. The server serves it at `GET /api/schema` (ETag, `X-Schema-Source`).
  A file is re-read when it changes, a URL at most once a minute; the browser reloads it on "refresh list" or a page reload.
- **Used for:** `enum` -> dropdown; `x-format: "color"` (or `format: "color"`) -> text + colour picker (alpha kept);
  `x-widget: "checkbox"` on a number -> 0/1 checkbox; `pattern`, `minimum`, `maximum` -> red border, value not applied;
  `description` -> tooltip. Unknown keywords and unknown fields are ignored: the field is edited by its value type.
- **Read subset:** `properties`, `patternProperties`, `items` (also the tuple form), local `$ref`, `oneOf`/`anyOf` at the field itself.
- **Not used for:** the merge rules (C#, golden tests), and no validation of whole files (the config tools do that).
- **Shown:** `schema <hash>` under "refresh list"; hover for the source.
