# MSP Challenge config editor (Blazor): technical design, phase 1

Status: **draft 2 for review by Marin**. No code has been written. Section 14 lists the decisions that are still open;
everything else in this document is my proposal and can be changed.

**Changes in draft 2 (3 December, after your answers and the Scriban material):**

- Generic configs are **editable** in phase 1 (section 7A). Editing a generic writes to the generic file. A region that
  is open only gets new labels; on save, overrides that now equal the generic are removed from the region file.
- Save policy is **errors block, warnings do not** (section 8.4, with the list of what is an error and what a warning).
- **Scriban templates are in scope** (section 8A, new): the editor keeps the `//scriban_*` fields, and writes the
  `<name>.json.scriban` file next to the template config on save. I reproduced the Unity generator and it matches your
  sample `NS_Basic.json.scriban` byte for byte (`scriban_reference.py`, section 8A.4). Because of this, **complete
  configs, also in the legacy shape, are now openable in phase 1** (D7 of draft 1 is reversed): the sample template is
  in the legacy shape.
- Number text: your expectation (`1.0`) is recorded as the working hypothesis, to be settled by the golden files
  (section 12.2).

**Changes in draft 3 (16 December, Scriban in the split format, section 8B):**

- Complete and legacy configs stay **read only**. Scriban is edited in the **split files**: a generic and a region may
  carry `//scriban_*` fields, and the editor writes a `.json.scriban` next to each of them on save.
- Each Scriban file is generated from **its own document**: a region file from the region, a generic from the generic.
  **EwE** asks for the parent file(s) of a region, renders each, merges the rendered JSON and returns one complete
  config. To split it again: `app:config:strip --parent=<generic>`.
- Saving one document writes one Scriban file; nothing else is rewritten.
- This replaces the "template mode" of 8A (an edit session for a complete template), and the rule of 8A.6 that a
  region or generic must not hold `//scriban_*` fields. 8A.1 to 8A.5 (the generator, the quirks) still apply as they are.

Inputs used: the handover (with the update of 3 December 2026), `config-editor-design-requirements.md`,
`copilot-task-editor-new-config-shape.md`, `moderator-knowledge-transfer.md`, the Unity project
(`CradleConfigEditor-MSPChallenge`, 176 C# files) with its three screenshots, and a checkout of
`MSPChallenge-Config-Tools` at `main` (`2c1f9db`): `src/`, `tests/`, `docs/`, `resources/`.
Requirement IDs (R-RULE-1 and so on) are those of the requirements document.

---

## 0. Summary

**What phase 1 is.** A Blazor WebAssembly editor, Chromium only, with no API. It opens a **folder** (or a region file
plus the folder it needs), shows the folder tree, shows one region as a **final config in columns** with a provenance
label on every value (`generic`, `overridden`, `region`, `none`), lets the user override and reset values and add
layers, creates new regions, and **writes edited files back into the folder**: region files, generic files, and for
Scriban template configs also the generated `.json.scriban` file next to them.

**The central idea.** The user edits **documents** (the region file), never the merged view. The merged view and its
labels are a **derived, incrementally recomputed projection** of (region document + generic chain). Because of this,
saving needs no strip step and no proof against a second implementation: what is written is exactly what was edited.
The price is that the C# merge must be right, which is what the golden tests are for.

**Six findings from the review that change or sharpen the plan** (details in section 2):

1. The Unity editor works on a **typed object model**, so it silently drops any key it does not know. The Blazor
   editor must work on a **schema-free JSON DOM** and use a *field catalog* (labels, editors, enums) only for
   presentation. The catalog is generated from the Unity attribute classes, not typed by hand.
2. The JSON written by Unity differs from the DOM values in four ways the catalog has to know about: booleans are `0/1`,
   colours are `#RRGGBBAA`, `layer_editing_type` uses `""` for "none", and `layer_type` is an object with numeric keys.
3. **Number text is inconsistent between two documents.** `ConfigOrder` and its test say a final/normalized config
   writes `1.0` as `1`; the moderator page says "`1.0` stays `1.0`". Region and generic files are written with
   `JSON_PRESERVE_ZERO_FRACTION`. This decides how byte-level golden tests are defined (section 12.2).
4. Real configs contain keys that differ **only in case** (restriction keys `ems_Wind_Farms|...` and
   `EMS_Wind_Farms|...`; `N_TURBINES` and `n_turbines`). The DOM must be case-sensitive, and key sorting must copy
   PHP's `strcasecmp`-then-`strcmp`.
5. **I could not generate the golden files in this session**: the sandbox has PHP 8.3, the tools need 8.4
   (`new Finder()->files()` does not parse), and the release downloads are not reachable from here. The six pinned
   configs are downloaded and their SHA-256 match `ConfigFixtures::CHECKSUMS`, but the split/merged/normalized outputs
   must be produced on your machine. Section 12.1 gives the exact commands and the folder layout the tests expect.

6. **Scriban templates are a second kind of document.** A template config is a *complete* config that carries editor-only
   `//scriban_*` fields and `{{ ... }}` placeholders. It is never split and never released; EwE turns its
   `.json.scriban` into the final config, which is what enters `ConfigFiles` and the split tools. The editor must
   preserve and edit those fields, regenerate the sidecar on save, and guarantee they cannot reach a region/generic file.

**Milestones** (section 13): M1 core with golden tests (including the Scriban generator), M2 folder store and tree,
M3 read-only column view with labels, M4 editing and saving (region and generic, and their Scriban files, D19, D20), M5 new region and add
layer, M6 non-Chromium fallback.

---

## 1. Scope of phase 1

In:

- Open a folder (recursive tree, classification by content), or open one region file and then point at the folder
  that holds its generics. Saving writes back **in place** in that folder.
- Edit generic configs (writes to the generic file) with a check of the regions that use it.
- Open complete configs in the new **or legacy** shape (legacy is converted on load, copied from the copilot task) and
  treat them as documents without a parent. This is how Scriban template configs are edited.
- Scriban support: keep and edit the `//scriban_*` fields, write the `.json.scriban` sidecar on save.
- Column view (Root, Layers, one layer, its states, one state, ...), provenance labels, override / reset / none.
- Create a new region: an empty region file that inherits everything; *add layer* from the generic layers.
- Chromium only; other browsers get a warning, read-only opening (`webkitdirectory`) and a zip download.
- Structural problems that the merge itself finds (missing/ambiguous/looping parent, generic layer that does not exist,
  unresolved layer reference). These are shown in the Issues tab.

Out (do not build, do not prepare beyond the seams in section 11): strip, split, schema validation, the reference
finder (rename/delete bookkeeping, also renaming a generic layer across its regions), the config tools API, the
Windows desktop host, undo of anything beyond the current session. Opening a legacy file **and splitting it** is
phase 2; phase 1 only edits it as a complete document.

---

## 2. What the review found

### 2.1 The Unity editor

Structure: `DataManager` loads a file with Newtonsoft into the typed class `DataModel`, builds UI "drawers" from
attributes on the fields (`[StringFieldDrawer]`, `[ListDrawer]`, `[NewLineFieldDrawer]` ...), and serialises the
typed object back on save. `MenuWindow` has Load, Save, Save as, Exit, Open tags list, Open region list, Open
references folder (and two empty server stubs).

What this means for the new editor:

| Unity behaviour | Consequence |
|---|---|
| Typed model: a key that is not a field of `DataModel` / `MetaData` / `SELData` ... is **dropped on save** | The new editor must not use typed models. R-EDIT-5 and R-RULE-6 (unknown keys, unknown simulations) cannot be met any other way. `simulation_settings` as an open-ended object is impossible in this model. |
| Fields have defaults (`new FishingPolicySettings()`, `layer_raster_minimum_value_cutoff = 0.05f`) and a value that is absent in the file is **materialised** on save | Absent vs `null` vs inherited has no meaning in Unity. The new editor needs the three states of R-RULE-1, so defaults must only be used as the *initial value shown for a new value*, never written implicitly. |
| `Bool01Converter`: booleans are `0`/`1` in JSON | Catalog encoding `Bool01`. |
| `ColourHexConverter`: `"#" + ToHtmlStringRGBA` | Colours are `#RRGGBBAA` (real files: `#7ECEFDFF`). Catalog encoding `ColourRgba`. |
| `EditingTypeConverter`: enum `none` is written as `""` | Catalog encoding `EnumEmptyAsNone`. |
| `layer_type` is `Dictionary<int, LayerTypeData>` with `AutoIncrement` | Numeric keys, numeric order, never a list. Add = next free index. |
| `layer_geotype`, `layer_raster_material`, `layer_raster_pattern`, `layer_special_entity_type`, state names, `approval`, ... are `StringEnumConverter` enums | Enumerations come from the catalog. The generator reads the C# `enum` declarations. |
| `HideIfValue("1/layer_geotype", raster)` | Visibility rules in the catalog (raster settings only on raster layers). |
| `ReferenceDropdownDrawer("Country layer", "meta.layer_name")` | Drop-down fed by a path in the *final* config (layer names). Needs the merged view, not the region document. |
| `DataSourceFieldDrawer` from `StreamingAssets/regions.txt` and `layer_tags.txt` (one value per line) | These two lookup lists are **editor data**, not config. Ship them as static assets, plus an "open a different list" later. They answer the "tags list / region list / references folder" menu items: in a browser they become a read-only viewer; editing them is out of phase 1. |
| `ConstraintManager`: Warning / Error / FatalError. Save is blocked on **fatal**, asks for confirmation on **error**, silent on warning | The handover says "while any issue exists the user cannot save". Unity is more lenient. Decided: errors block, warnings do not (8.4). |
| `RegisterConstraint` has 11 call sites (one is the definition) and several are commented out: `era_planning_realtime >= 5` (error) and `>= 9` (warning), a regex on SEL restriction-exception layer names, unique Scriban element names, "file exists" for the Scriban include, and the data-source "item must be in list" check | Phase 1 does not need a constraint engine. The Issues tab shows structural problems only. The Unity constraints are listed in appendix C for phase 2. |
| `ConfigMetaData`: `date_modified = DateTime.Now.ToShortDateString()` (culture dependent), `data_model_hash` = SHA-256 (upper-case hex) of the **Newtonsoft-indented JSON of the typed `DataModel`**, `errors` = number of constraint errors | The hash cannot be reproduced bit-for-bit (it depends on the Unity class shape). Nothing in the tools repo reads it; the schema only requires a string. See D5. |
| On save Unity also writes a **Scriban template** (`ScribanDataManager.GenerateScribanTemplateFromJson`), driven by `//scriban_*` keys | Now in scope: section 8A. The DOM keeps `//...` keys like any other key, and a port of the generator is specified there. |
| `CheckVersionCompatibility` compares `config_version` and `editor_version` (major/minor) and blocks a file written by a newer editor | Keep the idea: refuse a file whose `config_version` major/minor is newer than the editor's constant. |
| Layers list has index, drag handle, delete `x`; lists have `+`; fields can show `NULL` and placeholder "Empty string" | UI patterns to keep (section 9). |

The three screenshots confirm the column layout: Root (collapsible sections, then scalar fields), then the layer
(General / Interaction / Info / States / Editing Types), then one state. The "Config format updated" modal in the
second screenshot is the notice that the copilot task specifies; phase 1 shows it as a non-blocking banner, and only
phase 2 (legacy files) triggers it.

### 2.2 The PHP rules: what the port really has to do

I read `RegionConfigMerger`, `ConfigParents`, `ParentLocator`, `ConfigDirectory`, `ConfigOrder`, `LayerReferences`,
`ConfigSplitter`'s constants and the merge sections of the design document. The handover's list of "about ten special
cases" is right. Precisely, and with the function that defines each (this is the port checklist):

| # | Rule | PHP source |
|---|---|---|
| 1 | Region `meta` lists the layers, in its order. Entry with `msp_config_generic_name` = base is the pool's layer of that name, merged field by field; entry without = used as is. An entry naming a generic layer the pool lacks is an error, **unless it has `layer_geotype`** (then it is a complete alias layer). | `merge()`, loop over `$regionDatamodel->meta` |
| 2 | Fields of a layer: `deepMerge` (objects recurse, lists/scalars/`null` of the region replace). `msp_config_generic_name` is dropped from the result. | `mergeLayer()`, `deepMerge()` |
| 3 | `layer_info_properties`: generic items first (generic order); region item with the same `property_name` is `deepMerge`d into it, in place; other region items appended; a second region item with the same name is **appended, not merged again**; items without a string `property_name` are appended. If either side is not an array, the region value replaces. If only the generic has it, it is inherited. | `mergeInfoProperties()`, `mergeLayer()` |
| 4 | Restrictions: flatten both sides, generic first, region second. A generic entry is skipped if its start or end layer (base of `name|suffix`) is not in the region. Every entry's `startlayer`/`endlayer` is translated generic name to region layer name. Re-grouped under key `startlayer|endlayer` in order of first appearance. A reference that is not a layer of the config is **kept as is, with a warning**. | `mergeRestrictions()`, `LayerReferences::flatten/groupRestrictions` |
| 5 | `dependencies`: region has it, use it; otherwise the **pool's** if the pool has it; replaced whole. | `merge()` cases `dependencies` and the trailing `if` |
| 6 | `restrictions` is always present in the result (empty object if nothing). | trailing `if` in `merge()` |
| 7 | `simulation_settings`: names = `CEL, MEL, SEL` + every key of generic + every key of region (+ legacy keys). For each: region has explicit `null` -> `null`; region lacks it -> pool's value (SEL: filter additive lists); both objects -> deep merge (SEL: `mergeSel`); otherwise the region's value replaces. | `mergeSimulation()` |
| 8 | SEL additive lists (`shipping_lane_layers`, `port_layers`, `restriction_layer_exceptions`): generic items (filtered to layers the region has) then region items. Applies only when both sides are objects with array values. | `mergeSel()`, `filterAdditiveSel()`, `SEL_ADDITIVE` |
| 9 | SEL layer references are translated back from generic names: `shipping_lane_layers[]`, `country_border_layer`, `port_layers[].layer_name`, `restriction_layer_exceptions[].layer_name`, `heatmap_settings[].layer_name`, `risk_heatmap_settings.restriction_layer_exceptions[]`. **Note:** `heatmap_settings` is translated but is not in the additive list. | `LayerReferences::mapSel()` |
| 10 | `layerNameOf`: generic name -> region `layer_name` (default: the generic name if the entry has none); a layer without a generic name maps its own name to itself. A reference `base|suffix` keeps the suffix. | `merge()`, `$back` closure |
| 11 | Every other key of the region datamodel is copied untouched, in the region's key order; `meta` and `simulation_settings` appear at the position of the region's `meta` / of the first of `CEL, REL, SEL, MEL, simulation_settings`. | `merge()` switch |
| 12 | Metadata: the region's, minus `parent`. | `merge()` |
| 13 | Chain: root first, each level merged with `mergeGeneric()` (layers by generic name: child merges into parent's layer; sections merge like a region, but nothing is filtered out). At most **8** levels; loops, missing, ambiguous, not-generic are named errors. | `ConfigParents::chain()`, `poolOfParent()`, `mergeGeneric()` |
| 14 | Final key order: objects alphabetical (digits-only keys first, numeric), layers by `LAYER_KEY_ORDER`, lists keep order; whole floats written as ints. | `ConfigOrder` |
| 15 | Parent lookup: `metadata.parent` matches `^[A-Za-z0-9_-]+$`; the file `<name>.json` anywhere below the root; two files with that name is an error naming both; a file is a valid parent only if every layer has `msp_config_generic_name` and none has `layer_name` (or there are no layers). | `ConfigDirectory::isValidParentName`, `ParentLocator::locate`, `ConfigParents::isGeneric/assertGeneric` |

Three points where the documents disagree with each other or with the code. The code wins, and each is listed so you
can overrule it:

- **Always-region layer keys.** The requirements (R-RULE-7) name three; `ConfigSplitter::REGION_LAYER_KEYS` has four:
  `layer_name`, `layer_download_from_geoserver`, `layer_raster_minimum_value_cutoff`, **`layer_property_as_type`**.
  The handover has the four. I use the four.
- **Old-style keys over `simulation_settings`.** `RegionConfigMerger::layOldStyleOver` *deep-merges* an old-style
  `SEL` over the new-style one. The copilot task (4.1) deliberately says *replace as a whole*. These are different
  operations for different callers (server merge versus editor load). It does not matter in phase 1 (region files are
  new shape) but it will in phase 2, so the C# `ShapeConverter` follows the copilot task and the C# merge follows the
  PHP merge, and both have a test that names the difference.
- **Number text**, see 0 and 12.2.

---

## 3. Architecture

```
MspConfig.sln
  src/MspConfig.Core          net10.0, no UI, no I/O, no JS. Everything testable.
  src/MspConfig.Editor.UI     Razor class library: components, view-models, no host specifics.
  src/MspConfig.Web           Blazor WebAssembly host: Program.cs, JS interop, File System Access store.
  tests/MspConfig.Core.Tests  xUnit: unit + golden.
  tests/MspConfig.UI.Tests    bUnit (M3 onwards).
  tests/e2e                   Playwright (M4 onwards, Chromium).
  tests/golden/               src, normalized, split, final: produced by the PHP tools (section 12.1).
  tools/catalog-gen           one-off generator: Unity C# classes -> FieldCatalog.generated.cs.
  tools/golden.ps1            runs the config tools and fills tests/golden.
  docs/                       this document, the specs, scriban_reference.py (oracle for the generator).
```

Not yet created: `MspConfig.Desktop` (a host can be added later without touching Core or UI).

Target: current .NET LTS (.NET 10). No UI component library: the column browser, chips, diff display and list editors
are custom anyway, and the 340-layer lists need `Virtualize`. Plain Razor + CSS (see D8).

### 3.1 Core namespaces

| Namespace | Responsibility | Ported from |
|---|---|---|
| `Json` | DOM (`JNode`), reader, writer, canonical equality, key order | `ConfigValues`, `ConfigOrder`, `ConfigDirectory::encode`, `JsonSyntax` |
| `Documents` | `ConfigDocument` (a loaded file + its edits), `ConfigKind` detection, `ConfigSet` (the open folder) | `ConfigDirectory::scan`, `RegionConfigMerger::isStripped` |
| `Parents` | Name index, locate, chain resolution, `isGeneric`, typed errors | `ParentLocator`, `ConfigParents` |
| `Merge` | Pool building (`mergeGeneric`), region merge with provenance, `FinalConfig` view | `RegionConfigMerger` |
| `Provenance` | `Origin`, labels, container summaries | new (handover 12.1) |
| `Editing` | Edit commands, undo stack, the "equals inherited removes override" rule | new |
| `Catalog` | Field descriptors (generated) | Unity attributes |
| `Store` | `IConfigStore`, `IFilePicker`, `ISettings` (interfaces only) | handover 8.3 |
| `Scriban` | `ScribanTemplateGenerator`, compact writer, marker scan, `_Countries` | `ScribanDataManager.cs` (Unity), `scriban_reference.py` |
| `Tools` | `IConfigTools` (no implementation) | handover 0.2 |

### 3.2 Dependency rule

`Core` references nothing but the BCL. `Editor.UI` references `Core`. Hosts reference both and register
implementations of the `Store` interfaces. No component calls `IJSRuntime` directly.

---

## 4. The JSON model

`System.Text.Json`'s `JsonNode` is not enough (number text, case-different keys, exact output). Phase 1 needs a small
mutable DOM of our own. Files are at most about 2 MB, so a DOM in memory is fine.

```csharp
abstract class JNode { JContainer? Parent; }
sealed class JObject : JNode  // ordered, case-sensitive (ordinal) keys
{   IReadOnlyList<KeyValuePair<string,JNode>> Items;  JNode? Get(string key);  bool Has(string key);
    Set(key, node) /* keeps position if key exists, appends otherwise */  Remove(key);  Insert(index,key,node) }
sealed class JArray  : JNode  { List<JNode> Items; }
sealed class JString : JNode  { string Value; }
sealed class JNumber : JNode  { string Raw; /* exactly as read */ }
sealed class JBool   : JNode  { bool Value; }
sealed class JNull   : JNode  { static Instance; }
```

Rules:

- **Reader** is built on `Utf8JsonReader` with `AllowTrailingCommas = false`, comments off. It strips a UTF-8 BOM,
  keeps the **raw text of every number**, keeps objects in file order, treats keys as **ordinal** strings, and detects
  Git LFS pointer files (`version https://git-lfs.github.com/spec/v1`) before parsing, to report that instead of a
  JSON error. The top level must be an object. Errors carry line and column (a port of `JsonSyntax` is not needed:
  the `JsonException` thrown by `Utf8JsonReader` has `LineNumber` and `BytePositionInLine`; convert the byte offset to
  a column in characters).
  A **duplicate key** behaves like PHP's `json_decode` into `stdClass`: the first position, the last value, and a
  warning is recorded.
- **Numbers.** `JNumber` keeps `Raw`. Equality for "same as inherited" is `Canonical`: an integer-valued number below
  1e15 in absolute value is its integer text (so `5` equals `5.0`, as `ConfigValues::canonical`), integers beyond
  that stay `long`/text, other numbers are the shortest round-trip `double` text. Newly typed numbers are written as the user
  typed them after normalising (`5`, `0.05`, never `5.00`).
- **Writer** reproduces `ConfigDirectory::encode`: pretty print, 2 spaces, `": "` after keys, empty object `{}` and
  empty array `[]` on one line, `/` not escaped, non-ASCII not escaped, **U+2028 and U+2029 escaped** (PHP does this even
  with `JSON_UNESCAPED_UNICODE`), control characters as `\b \f \n \r \t` or `\u00xx`, LF line endings, one final
  newline. Numbers are written from `Raw`. Opening and saving without change must be **byte-identical** (scenario 2 in
  12.4).
- **A second writer** produces the compact Newtonsoft-style text that the Scriban generator needs (8A.4): no whitespace,
  numbers from `Raw`, minimal escaping. It shares the DOM and nothing else.
- **Key order.** Round trip keeps the file's order. A key *added* by an edit is inserted by these rules: in a layer,
  at the position given by `LAYER_KEY_ORDER` among the keys present (`msp_config_generic_name` first); in any other
  object, appended at the end. (The splitter's order for region files is "as the split writes them" and not
  alphabetical, so I do not re-sort region files; see D10.) The sort that *is* implemented is
  `ConfigOrder.compareKeys` for the **final config view and the golden comparison**: digits-only keys first in numeric
  order, then ASCII-case-insensitive compare, then ordinal compare as the tiebreak. PHP's `strcasecmp` folds ASCII
  only, so use `string.Compare` with a hand-written ASCII fold, **not** `OrdinalIgnoreCase` or a culture compare.
- **Cloning is explicit.** `JNode.DeepClone()`; the merge shares nodes with the source documents where nothing
  changes (copy on write), see section 6.

Size check: 1.7 MB is about 150k to 250k nodes. I expect parsing to take a few tens of ms in WebAssembly (to be measured in M1). Each node costs a small
object plus the `Items` entry, so memory is a few tens of MB per large document. A folder of 6 regions plus a 2 MB
generic is acceptable; documents are **loaded lazily** (only the files in the open chain are parsed, section 5).

---

## 5. Documents, the folder, and parent resolution

### 5.1 `ConfigSet`

The open folder as a snapshot:

```
ConfigSet
  Root: IFolder
  Entries: path -> FileEntry { Path, Name (no .json), Size, LastModified, Kind (lazy), Document? (lazy) }
  NameIndex: name -> [paths]            // all .json files, one scan, no contents read
```

The tree view needs `Kind` for every `.json` file ("classify each by content"). Reading 340 files of 1 MB is possible
but slow to show. Plan: classify **lazily and in the background**, in order of appearance, with a cheap pre-test on the
first 64 KB of text (does it contain `"metadata"` and `"datamodel"`?), then a full parse only for the files that
pass. The tree shows a spinner badge until a file is classified. Files above a size limit (default 8 MB) are listed
but not classified, with a message.

`Kind` (from the decoded data, never from name or folder; the order follows copilot task section 4):

| Kind | Test |
|---|---|
| `Invalid` | not JSON, not an object, LFS pointer. Message with line/column. |
| `Other` | no `metadata` object or no `datamodel.meta` array. Shown greyed, never touched. |
| `Generic` | `isGeneric`: every layer has `msp_config_generic_name` and none has `layer_name`, or there are no layers. (Port of `ConfigParents::isGeneric`.) |
| `Region` | has layers, not generic, and (`metadata.parent` exists **or** any layer has `msp_config_generic_name`). |
| `Complete` | has layers, not generic, not stripped, `simulation_settings` present or none of `CEL/REL/SEL/MEL` directly in `datamodel`. Opens as a document with an empty pool (no parent: every value is `region`, the chips are hidden). |
| `Legacy` | not stripped and at least one of `CEL/REL/SEL/MEL` directly in `datamodel`. Opens like `Complete` after `ShapeConverter` (copilot task section 5) has converted it in memory; a non-blocking banner says "This config was in the old format. It is converted to the current format when you save it." |

One flag is computed next to the kind, on `Complete` and `Legacy` files: `HasScribanFields` (any key starting with
`//scriban_` anywhere, found during the same parse). It makes the file a **template config** (section 8A). A template
config is never a parent and never a region. A `<name>.json.scriban` file next to it is not looked at (D19).

An ambiguous case, a generic config that also has `metadata.parent` (a child generic), is `Generic` with a parent.

### 5.2 Resolution

`ParentResolver` is a port of `ConfigParents::chain()`:

1. Start with the region's `metadata.parent`. Validate with `^[A-Za-z0-9_-]+$` (named error otherwise).
2. `NameIndex[name]`: none = `Missing` (message names the file and what needs it: *Missing: generic.json, the parent
   of north_sea.json*), two or more = `Ambiguous` (names both paths, sorted).
3. Load the file, check `isGeneric` else `NotGeneric` (names the first offending layer index).
4. Follow its `metadata.parent`. Detect a loop, stop at 8 levels (`TooDeep`).
5. Return the chain root first.

Errors are typed (`ParentProblem { Code, Parent, NeededBy, Paths }`) with the same reason codes as the PHP
`ConfigParentException` so that Issues text and the golden error cases match. Names are the file name without
`.json`, so an *entry in a different folder* with the same name as a parent is the ambiguity case. The duplicate-name
check also runs when the editor **creates** a region file (R-PARENT-1).

### 5.3 "Open a region file"

The browser's `showOpenFilePicker` gives one file and no access to its neighbours, so the parents cannot be found.
Flow: the user picks the file, the editor reads `metadata.parent`, and asks for the **folder** (`showDirectoryPicker`,
with the start directory hint set to the file's picker) that contains it or the generics. From then on it is the same
as *open folder*, with the file selected. If the file is `Complete` (no parent needed), no folder is asked, and the
single file is edited and saved in place (the handle from the file picker is writable).

---

## 6. Merge with provenance

This is the heart of the editor and the part most likely to drift from PHP, so it is specified in detail.

### 6.1 Inputs and outputs

```
Pool          = merge of the generic chain (ConfigParents::poolOfParent): a generic-config JObject, cached per chain
Region        = the region's JObject (the document being edited; mutated by edits)
FinalView     = MergeEngine.Merge(Pool, Region)  ->  tree of ViewNode
```

```csharp
sealed class ViewNode {
    string Key; JNode Value;                 // effective value (shared with a source document where possible)
    Origin Origin;                           // Generic | Overridden | Region | None | Container | Computed
    string? GenericFile;                     // for Generic / Overridden: which file in the chain supplies the base
    JNode? InheritedValue;                   // for Overridden and None: what the pool has
    IReadOnlyList<ViewNode>? Children;       // materialised lazily when a column opens it
    int OverrideCount;                       // for Container: number of descendants that are not Generic
}
```

`Computed` is for values the merge produces that are in neither document as such: the translated layer references
and the regrouped restriction keys. They are shown with the `region` or `generic` label of their source item, plus a
small "translated" marker.

### 6.2 Labels (handover 12.1, made precise)

For a leaf or a replace-as-a-whole value at path `p`:

| Region document has `p`? | Pool has `p`? | Origin |
|---|---|---|
| no | yes | **Generic** (file = the chain member that supplies it) |
| yes, value `null` | any | **None**. `InheritedValue` is the pool value (possibly absent). If the pool has nothing there, the node also gets a "redundant" flag, because R-SAVE-3 says such a `null` is not stored (except the always-present `CEL/SEL/MEL`) |
| yes, value not null | yes (and not equal after `Canonical`) | **Overridden**, `InheritedValue` = pool value |
| yes, value not null | yes (equal) | **Overridden** + "same as inherited" flag; the editor offers *reset* and highlights it (a hand-edited file can contain this; the editor itself never creates it) |
| yes | no | **Region** |
| never generic (section 6.5) | n/a | **Region** ("region, always") |

For an **object** that exists on both sides, the node is a `Container`: its own label is "mixed", its dot shows
`OverrideCount`, and its children carry the labels. For a **list that replaces**, the list as a whole gets the label
(Generic / Overridden / Region / None); items have no label of their own. For an **additive list** (restrictions, the
three SEL lists, `layer_info_properties`) each *item* has a label: Generic items are fixed and cannot be removed
(R-RULE-3), Region items can be edited and removed. A `layer_info_properties` item that exists on both sides is a
container whose fields are labelled individually.

A **layer** entry: `FromGeneric` (has a generic name that exists in the pool), `Alias` (generic name that does not
exist in the pool, but the entry is complete), `RegionOnly` (no generic name). A generic layer that the region does not
list is shown in the *available* group, not as part of the final config.

### 6.3 Algorithm: unit-wise, incremental

The final config is merged as independent **units**; a unit is the smallest piece that can be recomputed on its own:

| Unit | Depends on |
|---|---|
| each top-level scalar/object of the region datamodel (everything copied as is) | its own region value only |
| each layer entry `meta[i]` | its region entry + the pool layer of its generic name |
| `restrictions` | the pool's restrictions, the region's, and the **layer-name map** |
| `simulation_settings.<name>` for each simulation | pool's, region's, and the layer-name map (SEL only) |
| `dependencies` | the region's, else the pool's |

An edit reports the **path it changed** in the region document. The engine maps the path to a unit and marks it dirty:

- a change inside `meta[i]` dirties that layer unit **and**, if `layer_name` or the generic name or the set of layers
  changed, also marks the **layer-name map dirty**, which dirties `restrictions` and `simulation_settings.SEL`
  (they translate references through it);
- a change in `restrictions`, `dependencies`, or one simulation dirties that unit only;
- a change elsewhere dirties one scalar.

Cost: a typical edit re-merges one layer (a few hundred nodes). A layer add/remove/rename re-merges the SEL object and
all restrictions (thousands of entries, still a few ms). A full merge of the largest config is the cold-start cost:
PHP does about 70 ms on the server for it; I expect 50 to 150 ms in WebAssembly. The 2-second budget of acceptance
scenario 14 is not at risk.

`Merge(pool, region)` for a fresh load is the same code path with every unit dirty.

### 6.4 The warnings the merge produces

`$warnings` in PHP becomes `MergeResult.Issues`. Two come for free and are what phase 1 uses in place of the
reference finder:

- *Layer reference "X" is not a layer of this config, kept as is* (restrictions and SEL), which is exactly what the
  user needs to see after *remove layer*.
- *Layer "X" refers to the generic layer "Y", which is not in the generic config*, as a typed issue with the layer
  index so the Issues tab can select it.

They are stable `Code`s, not just text (`unresolved_reference`, `missing_generic_layer`), so phase 2 can merge them
with API results.

### 6.5 What is never generic (always `region`)

- Layer keys: `layer_name`, `layer_download_from_geoserver`, `layer_raster_minimum_value_cutoff`,
  `layer_property_as_type` (`REGION_LAYER_KEYS`).
- Datamodel: `restrictions` (`REGION_DATAMODEL_KEYS`), and by the design document: plans, policy settings and all other
  top-level fields, `SEL.port_intensity` (`SEL_REGION_ONLY`), and MEL (region-specific except KPI categories).
  These are labelled `region` **even when the pool happens to have a value**, because the merge never reads it. (If
  the pool has `edition_name`, the region still decides; the pool value is not shown as inherited.)
- Open question for the golden run: whether a generic file ever contains these. If a generic has `restrictions`, the
  merge **does** add them up (`mergeRestrictions` reads the pool's), so they would be `Generic` items. The design says
  generics have none today; the code supports both and so does this engine.

### 6.6 Final-config key order and number text

The `FinalView` is only a *view*. It is ordered for the **golden comparison** (`ConfigOrder`) by a separate
`FinalConfigWriter`; the column view shows the keys in the order the merge produces them (region order, with
pool-only keys appended), because that is what lets a user find the key they just overrode. The writer applies
`ConfigOrder`, including the rule "whole float becomes int", behind an option so that both readings of the number
question can be tested (12.2).

---

## 7. Editing

### 7.1 Commands

All edits are commands on a **document** (never on the view): the region, a generic, or a complete/template config.
Each command knows how to apply and undo itself, and returns the changed path(s). Which document a command targets is
decided by *what is open*, not by the label of the value:

- in a region, every command targets the region document (an edit to an inherited value becomes an override);
- in a generic, every command targets that generic document (section 7A);
- the pool of a document is the merge of its parents, and is read-only to the commands of that document.

The table below says "pool" for what the document inherits; for a document without parent the pool is empty.

| Command | Effect on the open document |
|---|---|
| `SetValue(path, JNode)` | Writes the key. If the value equals the pool's (`Canonical`), **removes** the key instead (R-EDIT-3) and prunes empty parents (below). |
| `ResetValue(path)` | Removes the key; prunes empty parents. |
| `SetNone(path)` | Writes `null`. |
| `ReplaceList(path, items)` | For a replacing list that is inherited: the first edit **copies the pool's list into the region** (copy on write) and the editor shows "this replaces the list of the parent" (R-RULE-2), with a *reset* that drops the whole list. |
| `AddRegionItem(path, item)`, `RemoveRegionItem(path, i)` | For additive lists: only region items. The UI never offers removal of a Generic item. |
| `OverrideProperty(layer, property_name, field, value)` | `layer_info_properties`: finds/creates the region item with that `property_name` and writes only the field (R-RULE-4). |
| `AddLayer(genericName, layerName)` | Appends `{ msp_config_generic_name, layer_name, layer_download_from_geoserver, layer_raster_minimum_value_cutoff, layer_property_as_type }`. The three always-region values start from the generic layer's own value if it has one, else from the catalog default (`0`, `0.05`, `null`). **To confirm against the first golden split output** (D6). |
| `AddRegionOnlyLayer(...)` | A complete layer from catalog defaults, no generic name. |
| `RemoveLayer(i)`, `MoveLayer(from,to)` | Edits the region `meta` array. After remove, the merge issues list shows unresolved references. |
| `ReplaceDependencies(set)` | Whole-set replacement; the UI warns (R-RULE-5). |

**Pruning.** After a removal, an object in the region that has become `{}` is removed **only if the pool has an object
at that path** (an empty region object is a no-op over a pool object, but is data where the pool has nothing).
A `meta` entry with only `msp_config_generic_name` and `layer_name` stays: it is the layer's membership.

**"Typing the inherited value removes the override."** `Canonical` equality, so `5` and `5.0` are the same. The
comparison is made against the pool value at that exact path; for a list, against the whole pool list. For a value
whose pool counterpart is absent, nothing is removed.

**Where does an edit to a `generic` value go?** In a region view: into the region, as an override; the label changes to
`overridden` immediately and the generic value is shown next to it with *reset*. To change the shared value itself,
open the generic (section 7A). The value row of an inherited value in a region view has a link "open in generic" that
selects the same path in the generic that supplies it.

### 7.2 Undo and redo

A linear command stack per open region (R-EDIT-4 is a SHOULD). Since commands are small and the document is the only
state, undo = apply the inverse. "Changes of this session" = diff of the region document against the text as opened,
computed on demand with `Canonical` equality and shown as a list of paths with old/new.

### 7.3 Dirty tracking and unsaved changes

A document has `OriginalText` (as read), `Dirty` (command stack position differs from the saved position), and the
`LastModified` of the file at read. Closing or opening another file with unsaved changes asks (as Unity does).

### 7A. Editing a generic config

A generic is edited like any other document: the same commands, the same column view, with the pool being **its own
parents** (a generic can have a parent). Edits are written to the generic file and nowhere else.

**What the view of a generic is.** The Root column of a generic lists its layers by **generic name** (there is no
`layer_name`), its `simulation_settings`, `dependencies`, and the `layer_names` map. The merge engine runs in *generic
mode* (`RegionConfigMerger::mergeGeneric`: layers matched by generic name, all layers of parent and child kept, sections
combined but nothing filtered). Labels are relative to the parent chain: `generic` = from a parent, `overridden`, `region`
is called `this file` in that view.

**Commands specific to a generic:** `AddGenericLayer(name)` (a complete layer from the catalog defaults, plus an entry
in `layer_names`: R-PARENT-5), `RemoveGenericLayer(name)` (refused while a region in the open folder lists that
generic name; the message names the regions), `SetLayerNames(name, [layer names])`. Renaming a generic layer rewrites
every region that lists it, which is multi-file and needs the reference bookkeeping: phase 2.

**Open regions follow the generic.** When a generic document changes (an edit, or a reload from disk), the pool cache of
every region whose chain contains it is invalidated and its open view is re-merged. Nothing is written to the region
file. The labels update, and an override that now equals the generic value shows the chip `= generic` ("same as
inherited").

**Pruning on save of a region.** When a region is saved, overrides that equal the inherited value are **removed from
the file**: the value has moved to the generic. Exact rule, so that nothing else is touched:

- only keys whose value `Canonical`-equals the pool value at the same path are removed (a replaced list or the whole
  `dependencies` set counts as one value);
- never removed: the always-region layer keys (`layer_name`, `layer_download_from_geoserver`,
  `layer_raster_minimum_value_cutoff`, `layer_property_as_type`: the splitter keeps them even when equal), the
  `msp_config_generic_name` / `layer_name` membership of a layer entry, items of additive lists, `metadata`;
- an object that becomes `{}` is removed only when the pool has an object there (section 7.1);
- the save dialog lists the removed paths ("3 overrides now equal the generic and were removed") so nothing disappears
  silently. This applies to every save of a region, also when the user changed something unrelated.

**Impact check before a generic is saved (R-PARENT-3).** The editor finds the regions that have this generic in their
chain (name index plus `metadata.parent`, the same data as the "used by" view), merges each of them with the old and
the new generic, and shows per region: number of final-config values that change, new merge issues (unresolved
reference, missing generic layer), and any merge error. A region that would get a merge **error** blocks the save of
the generic (errors block saves, section 8.4); other differences are shown, not blocking. Phase 1 shows counts and the
first few changed paths per region; a full side-by-side diff comes later. Regions that are not in the open folder cannot
be checked: the dialog says so.

**Source of truth.** The editor edits the files of the folder it was given. The split format is being finalised and becomes the format used everywhere, also on the MSP server side, so the editor does not treat watcher output folders specially (decided by the user; the earlier `.split`/`.merge` warning is dropped). The external-change check at save (8.1) still applies.

---

## 8. Saving, new regions and metadata

### 8.1 Save

A save writes **one file per dirty document**: a region, a generic, or a complete/template config, and for a template
config also its sidecar (section 8A). A dirty region and a dirty generic are two independent saves; *Save all* runs
them one after the other, generic first, so that a region is never written against a generic that failed to save.

1. Refuse if there are **errors** in the document (section 8.4). Warnings do not block.
2. Refuse if the file's `LastModified` on disk differs from what was read (external change; the watcher script
   rewrites outputs). The user chooses *reload* or *overwrite*.
3. Regions only: prune overrides that equal the pool (section 7A) and list what was removed.
4. Update `metadata`: `date_modified`, `data_model_hash`, `errors`, `editor_version`; keep `config_version` and
   `metadata.parent` (section 8.3).
5. Template configs only: generate the Scriban file text **in memory** (a generator error stops the save before
   anything is written).
6. Serialise with the writer (section 4). Write through `IConfigStore.WriteAtomicAsync`.
7. Re-read the written file with the Core reader, and compare it with the document in memory. If different, report
   a **save verification failed** error. (Cheap, and it catches writer bugs on real data.)
8. Template configs only: write the Scriban file `<name>.json.scriban` (after the JSON) and tell the user: "Scriban
   file has been created: <path>. Feed it with an export from Ecopath's MSP Tools." If that write fails, the JSON stays
   saved and the message says the Scriban file was not written.
9. Mark clean; remember the new `LastModified` values.

`createWritable()` writes to a swap file and replaces the target on `close()`, so a failed write leaves the original.
That is atomic per file; a power cut between the browser's own steps is outside our control, and two files (JSON and
sidecar) can not be made atomic together, hence the order above.

### 8.2 New region

*New region* = a new file in a chosen folder, parent chosen from the `Generic` files, name checked for uniqueness in
the whole tree (R-PARENT-1). The initial document:

```json
{
  "metadata": { "parent": "<generic>", "date_modified": "...", "data_model_hash": "...", "errors": 0,
                "editor_version": "<v>", "config_version": "<v>" },
  "datamodel": { "meta": [] }
}
```

This is **minimal** and valid for the merge (layers: none; everything else inherited or absent). But a playable
region needs the region-only fields (`edition_name`, `region`, `start`, `end`, `era_*`, `countries`, `minzoom`,
`maxzoom`, `restrictions`, `policy_settings`, ...), and those have no generic to inherit from. So the view shows
them as **empty `region` slots** with the Unity defaults as placeholders ("not set"), the Issues tab lists "required
field missing" for them, and the user fills them in. The *list* of required region-only fields comes from the schema's
`datamodel.required` (appendix D), which I have read: `restrictions, plans, dependencies, simulation_settings, meta,
expertise_definitions, objectives, edition_name, edition_colour, edition_letter, region, start, end, era_total_months,
era_planning_months, era_planning_realtime, countries, minzoom, maxzoom, ...`. Note that `simulation_settings`,
`dependencies` and `restrictions` are required **in the final config**, not in the region file; the merge supplies
them. The merge supplies `restrictions` and `simulation_settings` always, and `dependencies` only when the pool has them;
everything else on the list is region-only and is flagged. See D6.

### 8.3 `data_model_hash` and friends

`data_model_hash` lives in `metadata` of every config file and is **required by the schema** (a string). Unity writes the
SHA-256 (upper-case hex) of its serialisation of the datamodel. In the tools repository only the schema mentions it, and
I have not seen the server repository, so whether anything compares it is still open (D5). Until that is known, the
editor writes: SHA-256, upper-case hex, of the UTF-8 bytes of the written `datamodel` object **of that file** (not of
the final config), with our writer and LF newlines. It changes whenever the file's datamodel changes and does not depend
on the generic.

`date_modified` = `dd/MM/yyyy`, invariant culture (the real files have `31/08/2026`; the sample template has
`3/27/2025`, which is Unity on a US-culture machine; the schema accepts any string). `errors` = number of error issues
at save; since errors block saving (8.4) this is always `0` in a file the editor wrote.

### 8.4 Issues and severity

Severity decides what the editor does: **errors block the save of the document that has them, warnings never do**,
info is only shown. The Issues tab lists them with the path (a click selects it). I have chosen the level of each
from what each problem does to the final config and to the server; please correct any you see differently.

| Severity | Issue (code) | Why |
|---|---|---|
| error | raw JSON field does not parse (`json_syntax`, with line and column) | cannot be written |
| error | parent chain broken: missing, ambiguous, loop, too deep, not a generic, invalid name (`parent_*`) | the merge can not run |
| error | a region entry names a generic layer the pool does not have and is not a complete alias layer (`missing_generic_layer`) | the merge throws |
| error | the same `property_name` twice in one layer (R-RULE-4) | the keyed merge is ambiguous |
| error | a raster layer without `layer_width` / `layer_height` (R-RULE-8) | the server refuses it |
| error | a new file whose name is already used in the tree (R-PARENT-1) | breaks parent lookup |
| error | a scriban field (`//scriban_*`) in a region or generic document (8A.6) | would reach the server through the split |
| error | `era_planning_realtime` below 5 | Unity's registered error |
| warning | a layer reference that is not a layer of this config (`unresolved_reference`, from the merge) | the merge keeps it as is; the config loads, the reference is dead |
| warning | required region fields not filled in (a new region is incomplete until they are) | not playable yet, but a legitimate work in progress |
| warning | `era_planning_realtime` below 9 | Unity's registered warning |
| warning | duplicate Scriban for-loop element names (Unity registers this constraint) | the template would have clashing variables |
| warning | Scriban include file named but not found next to the config; a for-loop list with more than one item (8A.4) | the template may not process |
| info | an override that equals the generic ("will be removed on save"); a `null` where the pool has nothing | cosmetic, the save fixes it |

Why "required fields missing" is a warning and not an error: a new region can not be saved at all until every
region-only field is filled in if it were an error, which makes it impossible to stop halfway. If you prefer the
strict reading, it is a one-line change (D4a).

---

## 8A. Scriban templates

Source: `Scriban Templates` (the PDF), the sample `NS_Basic.json` + `NS_Basic.json.scriban`, and
`ScribanDataManager.cs`, `ScribanForLoop(s)Data.cs`, `DataManager.SaveAs` of the Unity project.

> **Draft 3:** the parts of 8A about *template mode* (a complete config as an edit session, 8A.2, 8A.5, 8A.6) are
> replaced by section 8B. The generator and its quirks (8A.3, 8A.4, 8A.7) are unchanged and are used by 8B.

### 8A.1 What the pipeline is, and where the split fits

```
 config editor                       EwE development version                      config tools
 ─────────────                       ───────────────────────                      ────────────
 Scriban templates/NS_Basic.json  ─┐
 Scriban templates/NS_Basic.json.scriban  (generated by the editor on every save)
 Scriban templates/include.json.scriban   (written by a programmer, per model)
                                   └──►  "Process JSON.Scriban template"  ──►  ConfigFiles/NS_Basic.json
                                          (EwE model data + template)             (final, complete, no scriban fields)
                                                                                          │
                                                                          normalize ► split ► generic + regions ► merge ► server
```

- A **template config** is a *complete* config (no parent) that contains editor-only fields (`//scriban_*`) and
  Scriban expressions (`{{ lpe.Name }}`) as ordinary string values. It is not valid against the schema and is **never
  split, merged or released**.
- Its **sidecar** `<name>.json.scriban` is derived from it on every save. Nobody edits it by hand ("there should be no
  need for the modeller to code the Scriban template").
- **EwE** (not the editor, not the config tools) turns the sidecar plus the EwE model into the **final config**. The
  generator strips all `//scriban_*` fields from the sidecar, so the final config has none. (`//comment` fields are not
  stripped and do occur in final configs: the PDF shows them in the processed output.)
- The **split tools start after this point** and know nothing about Scriban. The new split format does not change this
  pipeline. It changes only what the editor must do afterwards, if anything: the final config in `ConfigFiles` is
  complete, so it is split as before.

So the split format and the template workflow stay independent, and the editor's two jobs are independent too:
*template mode* (a complete document, with sidecar) and *split mode* (generic + regions, never with Scriban fields).

### 8A.2 Which documents are templates

By **content**, like everything else: a `Complete` or `Legacy` file with a `//scriban_*` key anywhere (section 5.1
flag). The `.json.scriban` file next to it plays no part (D19). A brand-new template has no such key yet; **New template**
(menu) creates a complete config and marks it as a template for the session, and the first save that has at least one
for-loop writes the Scriban file. Unity does the same: when no for-loop is defined, no sidecar is written (`replacements.Count == 0`).

A template shows a badge **Template (not for release)** in the tree and the title bar. Tree entries of a folder
that contains templates next to configs the tools read get the hint: "keep templates outside the folder the config
tools read, or `--exclude` them".

### 8A.3 The fields

| Field | Where | Meaning |
|---|---|---|
| `//scriban_include_file` | `datamodel` root | name of a file next to the config whose text is put at the head of the sidecar (`include.json.scriban`) |
| `//scriban_for_loop_array_name`, `//scriban_for_loop_element_name` | on an **object that is an item of a list** (a layer, a fleet) | "repeat this object for each element of the EwE array `<array_name>`, calling it `<element_name>`" (**item form**) |
| `//scriban_for_loops` | on an **object that has list fields** | a map `<list field name>` -> `{ "//scriban_for_loop_array_name", "//scriban_for_loop_element_name" }`: the **first item** of that list is the template item (**container form**) |
| `//comment` | anywhere (Unity: fleets) | an ordinary comment; kept, shown, not special |

The generator is **structural**: it finds the markers wherever they are, it does not depend on the catalog. The catalog
only decides where the editor *offers* them, copying Unity: item form on layers (`MetaData`), container form on
`MELData`, `PolicyFiltersData`, `MELEcologyCategoryData` and `FleetInfo` (Unity creates one entry per list-valued field;
an entry with neither name is not written, and the whole map is omitted when no entry has a value:
`SkipEmptyScribanForLoopData`). Editors: a group "# Scriban For-loop" with the two text boxes on layers and on items,
a group "# Scriban For-loops" on the containers (one row per list field, "For-loop settings" opens the two boxes), and
a text box "Scriban include file" in the Root column. Anything else that carries a `//scriban_*` key shows it in
"Other fields" and is still honoured by the generator.

Scriban fields are **editor-only data**. They live in the DOM like every other key, they are written back to the template
config unchanged, and the **merge, the labels and the tools never see them** (a template has no pool).

### 8A.4 The generator (executable specification)

`ScribanTemplateGenerator.Generate(doc, includeText, eezLayer) -> string?` in Core, a pure function. Returns `null`
when the document has no for-loop. I reproduced the Unity algorithm in Python (`scriban_reference.py`, next to this
document) and ran it on your sample: **the generated body is byte-identical to `NS_Basic.json.scriban`** (672,309
characters, 16 loops including the nested ones). The C# port must pass the same test; the Python file is the oracle for
cases that have no sample.

1. **Compact text.** Serialise the document with Newtonsoft's compact form: no whitespace, keys in DOM order, numbers
   as written (`0.0` stays `0.0`, the sample has `"value":0.0`), strings escaped for `"`, `\` and control characters
   only (no `\u2028`, no `\/`, non-ASCII as is). This is a second writer next to the PHP-style one (section 4).
2. **Collect replacements** by walking objects and lists, with a path (`datamodel.policy_settings.fishing.fleet_info.fleets`):
   - container form: for each entry of `//scriban_for_loops` whose key is a field of the same object, whose entry has
     both names as strings, and whose field is a non-empty list: record, for the **first item**, `search` = compact JSON
     of the item, `replace` = `"\n{{- for <element> in <array> }}\n"` + **indented** JSON of the item (2 spaces,
     `": "`) + `"\n{{ if !for.last }},{{ end }}{{- end }}\n"`;
   - item form: for every object in a list that has both marker keys as strings: same record, path = list path + index;
     such an item is **not** searched further (markers inside it are not collected);
   - everything else is searched recursively (objects, and the objects in lists).
3. **Apply deepest paths first.** For each record, replace every occurrence of `search` in the text by `replace`; then
   find the nearest ancestor record on the path and apply the same substitution to **its** `search` and `replace`
   strings, so that an outer loop still matches after an inner one changed the text. (This is what makes the nested
   loops in the sample come out right.)
4. **Strip the markers** from the result: `,"//scriban_for_loop_array_name":"..."` (with an optional following
   `,"//scriban_for_loop_element_name":"..."`), `,"//scriban_for_loops":{...}` (balanced braces), and
   `,"//scriban_include_file":"..."`, each with the comma and whitespace in front of it.
5. **Prepend the include file** text (read from the config's folder; if it can not be read Unity continues without it and
   prints to the console).
6. **Prepend `_Countries`** when the config has a layer with both tags `Polygon` and `EEZ` (the first one found): for each of
   its `layer_type` entries that has a `countryCode`, `{"Code":<countryCode>,"Name":<displayName>,"Id":<value>}`, as
   `"{{-\n_Countries = <compact JSON array>\n-}}\n"`. With no such layer there is no header; with such a layer and no
   country codes the header is `_Countries = []` (the sample).
7. **Write** UTF-8, no BOM, no final newline (the sample has none).

Quirks of the Unity code, all inherited by a faithful port. They are the reason for some warnings, and the
port may later choose to fix them on purpose, with a test:

| Quirk | What happens | Editor behaviour |
|---|---|---|
| `search` is replaced **everywhere** it occurs | an identical object elsewhere in the file is expanded too | none yet; golden test pins the behaviour |
| the strip patterns need a **comma before** the marker | a marker that is the first key of its object stays in the sidecar | warning "scriban field is the first key of its object" (the editor writes new markers last) |
| only the first list item is the template | further items stay after the loop | warning "for-loop list has more than one item" |
| a `//scriban_for_loops` entry for a field that is not a list is ignored | no loop, no message | warning |
| markers inside an **item-form** item are not collected | an inner loop disappears (from reading the code, not tested) | warning when an item-form object contains another marker |
| a missing include file is silent | the sidecar lacks the include | warning (Unity has the same check, `FileExistsConstraint`) |

### 8A.5 What the editor does with it

- **Save of a template** (section 8.1 steps 5 and 8): generate in memory, write the JSON, write `<name>.json.scriban`
  next to it. The include file is read through the same folder store; in the single-file mode the folder is asked for once
  (same flow as 5.3), and without it generation is disabled and the template says so.
- **Open of a template**: nothing is checked against the Scriban file on disk; the tree badge says *template*, no more
  (D19). The file is rewritten on every save.
- **The generated text is also an Issue source**: the warnings of the table above, plus Unity's duplicate element-name
  check across the whole file.
- **Placeholders** such as `mel_{{lpe.Name | string.replace ' ' '_' }}` are ordinary strings. Fields that Unity types as
  number or bool can not hold them (also not in Unity); `RawJsonField` can.
- Reference drop-downs (country layer, SEL layers) offer the layer names as written, placeholders included.

### 8A.6 Keeping Scriban out of the split world

- **Region and generic documents must not contain `//scriban_*` keys.** If one does (hand edit, a template copied into
  the split folder), it is an **error** at save and a badge in the tree, so the marker cannot be released through a split.
  The merge copies unknown keys as is, so the tools would not remove it.
- A **template config can not be given a parent** and can not be a parent: there is no command for it, and
  `isGeneric` is false for it.
- The editor never writes `//scriban_*` into a document that is not in template mode, and has no "export final" for a
  template: a template has unresolved `{{ }}`, so the only producer of a final config is EwE.
- `//comment` keys are normal data in every kind of document.

### 8A.7 Tests

1. The sample pair: `Generate` on the **legacy original** `NS_Basic.json` (not converted, so that the key order is the
   sample's) gives the body of `NS_Basic.json.scriban`. The header is `_Countries = []` plus the include text; the
   include file is not in the sample, so the test takes the include text from the head of the sample. A second test
   converts to the new shape first and checks that only the position of the simulation keys differs.
2. One test per quirk in the table (each pins the Unity behaviour), plus a first-key marker, nesting in both forms, a
   missing include file, an EEZ layer with and without country codes, `0.0` and exponent numbers, `\u2028` and `/` in
   strings, and an empty `//scriban_for_loops` map (nothing written).
3. Round trip: open the template, save without a change: the JSON text is unchanged except for the metadata and
   (once) the shape and final newline; the regenerated sidecar differs from the old one only in the metadata.
4. Region/generic documents with a marker: save is refused with the error.

---

## 8B. Scriban in the split format (draft 3)

### 8B.1 The idea

The editor edits only the split format (a generic, and regions with a parent). The Scriban fields move into that format:

- A **generic** and a **region** document may contain `//scriban_*` fields (for-loops on layers and on list items, the
  include file on `datamodel`). They are ordinary keys in the document, like `//comment`.
- On save the editor writes a Scriban file next to the document: `generic.json` gets `generic.json.scriban`,
  `<region>.json` gets `<region>.json.scriban`.
- A complete config (also a legacy one, like `NS_Basic.json`) is **not edited**. It is converted once by the split
  (8B.6) and from then on the generic and the region are the source.

### 8B.2 What goes into each Scriban file

The generator of 8A (`ScribanTemplateGenerator.Generate(doc, includeText, eezLayer)`) is run on **the document that is
saved, as it is**: the region file for a region, the generic file for a generic. Nothing is merged by the editor.

**EwE does the merge, after the rendering.** (Decided 16 December; I had proposed a merged Scriban file for a region,
which is not needed.) For a region file, EwE:

1. asks for the parent file(s) of the region (the `.json.scriban` of each generic in the chain, next to the region's),
2. renders each Scriban file with the EwE model: the output of each is **plain JSON** (a generic and a region file again,
   loops expanded, placeholders filled),
3. merges the rendered documents with the normal region merge (the same rules as the server and the config tools),
4. returns **one complete config**. The merge drops `msp_config_generic_name` and the `//scriban_*` markers are gone
   (the generator stripped them), so this is a normal final config.

Merging the rendered JSON is safe, while merging the unrendered text would not be (a Scriban file is not JSON). The
merge in EwE can use the Core merge of this editor (it is C#) or call the config tools; to be chosen on the EwE side.

To split such a complete config again against the existing generic, use the config tools: `app:config:strip
--parent=<generic> --apply` (8B.7, item 1 is to test that the generic's own `//scriban_*` fields survive).

Markers behave like any other field in the split format:

- A region layer that names a generic layer (`msp_config_generic_name`) inherits that layer's `//scriban_*` markers in
  the editor's merged view. The region may override a marker (a normal override; equal values are removed on save).
- A list that the region replaces replaces the markers of its items too (copy-on-write, as for every list).
- `//scriban_*` fields are **always allowed** in the editor, whatever the schema says (they are not in the schema), and
  are not checked by the schema validation of the editor. They are shown in a group "Scriban (editor only)" (M3).

### 8B.3 Save

Section 8.1 gets the following, for a document that contains a `//scriban_*` field **or** whose Scriban file exists:

1. Generate the text in memory from the document (a generator error stops the save, as in 8A.5).
2. Write the JSON document, then its Scriban file, then tell the user: "Scriban file has been created: <path>.
   Feed it with an export from Ecopath's MSP Tools."
3. One document, one Scriban file: saving a generic does **not** touch the Scriban files of its regions (they do not
   depend on the generic's text).
4. If the Scriban file cannot be written, the JSON is already saved and the message says the Scriban file is stale.
   *Regenerate Scriban files* (a menu action on the folder) writes all of them again, also after a change outside the
   editor.
5. No `//scriban_*` field and no Scriban file: nothing is written (as D14: only with at least one for-loop).

### 8B.4 What replaces the guard of 8A.6

A `//scriban_*` field in a split file used to be an error, so it could not reach the server. Now:

- The **editor** does not block it any more. A file that holds such a field gets the badge *template* (not for release)
  in the tree, as in 8A.2.
- The **config tools** are the guard: `app:config:validate`, `split`, `strip` and the schema check report a `//scriban_*`
  key as an error in the folder they release from, and `merge`/`merge-all` never write it into a final config. The
  template split files live in their own folder (D16: not in `ConfigFiles`), so the released files stay free of them.
  This needs a small change in the tools (item 1 of 8B.7).
- The released final config comes from EwE (the generator strips the markers); then the existing flow follows:
  normalize, split, merge. Nothing in the server changes.

### 8B.5 What happens to the old template mode

- No edit session for complete templates (the `IsTemplate` read-only state stays: they open, they are not edited).
- *New template* (M5) becomes *new generic* / *new region* with Scriban fields; there is no separate document kind.
- A Scriban file next to a split file is still never read on open (D19); it is derived output.

### 8B.6 Migration of the existing template

`NS_Basic.json` (legacy shape, with `//scriban_*` fields) goes through the split to a generic and a region file, once.
The split must carry the `//scriban_*` keys through unchanged. Check: after the split, merging gives back the original
(the tools already verify this for every config), and `Generate` on the merged result gives the same text as on the
original (the sample `NS_Basic.json.scriban` is the oracle of 8A.7).

### 8B.7 Open points

1. **Tools:** the split, `strip`, `normalize`, `merge` and `validate` must keep the `//scriban_*` keys of a generic and a
   region as they are. To be tested (with `NS_Basic.json` split once, and a re-strip against an existing generic), and
   the guard of 8B.4 is added to validate/split/strip.
2. **A region file on its own:** the generator looks for the EEZ layer (the country codes in the header `_Countries`).
   A region file only names its layers (`msp_config_generic_name`), so the codes come from the generic's file. To check
   with the NS sample how the header of a region's Scriban file must look, so that EwE can use it.
3. **Names across the two files:** a generic layer named `{{ lpe.Name }}` and the region layer that names it must use
   the same pattern, so that both render to the same name (the merge matches by name). Probably a warning in the editor
   later; for now it is up to the modeller.
4. **EwE:** asks for the parents, renders each file, merges the rendered JSON, returns one complete config (8B.2).

---

## 9. The column view

### 9.1 Model

A path-addressed tree over the `FinalView`:

```
Columns: List<Column>
Column { NodePath Path, ViewNode Node, int ScrollTop, string? SelectedChildKey }
```

Selecting a child opens the next column to the right and drops the columns after it. A column renders **fields**
(scalar and small groups) and **navigable children** (objects, lists, dictionaries). The Unity attribute `NewLineFieldDrawer`
marks navigable children and `GetNameFromContent` gives a row its caption (`0/layer_name`, `0/state`,
`0/property_name`, ...); both go in the catalog.

Row layout: `[drag handle] [index] caption [label chip] [value editor] [x]`. The chip is the provenance label with the
generic file name in a tooltip when the chain has more than one level. A container shows the chip of its summary
("3 overridden"). A `none` value is rendered like Unity's black `NULL` cell. An inherited value is rendered
**read-only looking**, and editing it (typing, toggling) converts it to `overridden` at once; a *reset* icon (revert)
appears on every `overridden` and `none` row. Next to an `overridden` value the generic value is shown in a quiet
second line.

### 9.2 Editors

Mapping of Unity drawers to Blazor components:

| Unity drawer | Component | JSON encoding |
|---|---|---|
| `StringFieldDrawer` | `TextField` (nullable shows `NULL`) | string / null |
| `IntFieldDrawer`, `LongFieldDrawer` | `IntField` | number |
| `FloatFieldDrawer`, `DoubleFieldDrawer` | `NumberField` | number |
| `IntSliderFieldDrawer`, `FloatSliderFieldDrawer` | `SliderField` (+ number box) | number |
| `BoolFieldDrawer` | `CheckField` | `Bool01` (0/1) or true/false by catalog |
| `DropdownFieldDrawer` | `EnumField` | string, `EnumEmptyAsNone` for editing type |
| `ColourFieldDrawer` | `ColourField` | `#RRGGBBAA` |
| `ReferenceDropdownDrawer` | `LayerRefField` (options from the final view's layer names) | string |
| `DataSourceFieldDrawer` | `ListSourceField` (options from `regions.txt`, `layer_tags.txt`) | string |
| `ListDrawer` | `ListEditor` (virtualised, add, remove, drag reorder) | array |
| `DictionaryFieldDrawer` | `DictionaryEditor` (key + value, `AutoIncrement` for `layer_type`) | object |
| `NewLineFieldDrawer`, `InlineFieldDrawer`, `ExpandableFieldDrawer` | navigation / group | object |
| (not in Unity) | `RawJsonField` | any |

**Unknown content** (a key not in the catalog, an unknown simulation, a value of an unexpected type) is always shown
in a final group "Other fields", with the key, a type badge, and a `RawJsonField` (a text area with a syntax check and
line/column error). This is what satisfies R-RULE-6 and R-EDIT-5, and it also means a catalog gap is a presentation
problem, never data loss.

### 9.3 The Root column

Mirrors Unity's: the collapsible sections (Restrictions, Plans, Dependencies, Simulation Settings, Policy Settings,
Layers, Expertise, Objectives), then the top-level fields. Differences: *Simulation Settings* lists every key present
in the merged `simulation_settings` (CEL, SEL, MEL, REL, unknown ones), `null` ones shown as "none"; and *Layers*
shows two groups, **In this region** (the region's `meta`, with the drag handles and the add-from-generic action) and
**Available (generic, not in this region)** with an *add layer* action each. A *Dependencies* section that is `region`
shows a warning chip "replaces the whole set" (R-RULE-5).

### 9.4 Performance

`Virtualize` for any list over about 50 rows. A layer column has about 40 fields (cheap). `layer_type` and
`restrictions` are the big dictionaries; their rows are virtualised too. Components get a `ViewNode` and an
`OnChange` callback; the engine raises *unit changed* events so that only affected columns re-render. Label/value
changes do not re-render the Root column unless the Root-level summary (the override count of a section) changed.

---

## 10. The browser store

```csharp
interface IConfigStore {
    Task<IFolder?> PickFolderAsync();                     // showDirectoryPicker (readwrite)
    Task<IFileRef?> PickFileAsync();                      // showOpenFilePicker
    IAsyncEnumerable<FileInfoEntry> ListAsync(IFolder f); // recursive, .json only, path + size + lastModified
    Task<byte[]> ReadAsync(IFileRef file);
    Task<WriteResult> WriteAtomicAsync(IFileRef file, byte[] bytes, long? expectedLastModified);
    Task<IFileRef> CreateAsync(IFolder folder, string relativePath, byte[] bytes);   // fails if exists
    Task<long> GetLastModifiedAsync(IFileRef file);
    StoreCapabilities Capabilities { get; }               // CanWrite, CanPickFolder, ...
}
```

- **Web, Chromium:** `FileSystemAccessStore`, a small ES module wrapped by `IJSRuntime`. Handles live in a JS-side
  map; .NET holds opaque ids. Needs HTTPS or localhost and a user gesture for pickers; permission is requested
  `readwrite` once and re-requested after a restart. The last folder handle is kept in IndexedDB for *reopen last
  folder*. Files are read as `ArrayBuffer` and passed to .NET through the zero-copy `byte[]` interop path.
- **Web, other browsers (D2 of the handover):** a banner warns; if the user continues, `ReadOnlyInputStore` (an
  `<input type="file" webkitdirectory>` snapshot) opens the folder, `Capabilities.CanWrite = false`, and *Save*
  becomes **Download zip**: a zip (`System.IO.Compression`, in the base library for WebAssembly) of the changed files
  with the same relative paths, with an option for the whole folder.
- **External changes.** The browser has no file watcher (`FileSystemObserver` exists in Chromium but is not stable),
  so the editor **polls `lastModified`** of the open chain and of the tree every few seconds while the tab is
  visible, and on focus. Changed region file: reload prompt (or conflict at save). Changed generic: "the generic
  changed on disk; reload the pool?", since all labels depend on it.
- **Line endings.** The editor always writes LF. The moderator page already asks for `*.json text eol=lf`.
  A file read with CRLF is rewritten with LF on the first save and the editor says so once.

---

## 11. Seams for phase 2 (designed, not built)

```csharp
interface IConfigTools {   // no implementation in phase 1
    Task<VerifyResult> VerifyAsync(IReadOnlyList<DocumentSnapshot> files);
    Task<MergeResult>  MergeAsync(DocumentSnapshot region, IReadOnlyList<DocumentSnapshot> chain);
    Task<SplitProposal> SplitAsync(IReadOnlyList<DocumentSnapshot> files, SplitOptions o);
    Task<ValidationResult> ValidateAsync(DocumentSnapshot file);
}
```

What phase 1 does to make phase 2 cheap:

- the Issues model is `Issue { Severity, Code, Path, Message, Source (Local|Api) }`, so API results merge in;
- the merge returns a **canonical final config** (`FinalConfigWriter`) that can be sent to `verify` as the second
  opinion at save time; the save flow has a hook (`ISaveGuard`) that phase 1 leaves empty;
- `ShapeConverter` (legacy to new, copilot task section 5) is implemented and tested in Core in M1 (it is 30 lines),
  but only used by the loader behind a feature flag that phase 2 turns on;
- provenance labels already carry file names, so a split proposal ("new / changed / unchanged per file") can be shown
  with the same chips.

---

## 12. Test strategy

### 12.1 Golden data (to be produced on your machine)

Not producible here (section 0, finding 5). Please run, from the Config-Tools release (Windows executable or phar with
PHP 8.4), with `<src>` = the six pinned configs in their folders (they are downloaded and verified; I will hand them over
in `tests/golden/src`):

```powershell
$t = "config-tools-windows-x64.exe"          # or: php config-tools.phar
& $t app:config:validate  --dir src
& $t app:config:normalize --dir src        --output-dir golden/normalized
& $t app:config:split     --dir golden/normalized --original-dir src --output-dir golden/split --force
& $t app:config:merge-all --dir golden/split      --output-dir golden/final      # final configs: the oracle
& $t app:config:verify    --dir golden/split      --original-dir src
```

This is the pipeline of `watch-config-dir` (normalize, then split from the normalized copies with the originals as
check, then merge), so the golden files are what the moderator's windows produce. (Flags as in the moderator page, section 10; I could not run them, so adjust if a release differs. Record the release
tag in `tests/golden/VERSION.txt`.) Layout:

```
tests/golden/<id>/src/<folder>/<name>.json         the pinned original (legacy shape)
tests/golden/split/generic.json                    + <folder>/<name>.json (stripped)
tests/golden/final/<folder>/<name>.json            merge-all output = the oracle for the C# merge
tests/golden/normalized/...                        normalize output (for the number-text question)
```

One more golden pair needs nothing from the tools: `NS_Basic.json` and `NS_Basic.json.scriban` (supplied), for the
Scriban generator (8A.7). Add them as `tests/golden/scriban/`.

Plus the cases that exist **only** as PHP unit tests today (no data to download): I will port the tests in
`RegionConfigMergerTest` (43 cases), `ConfigParentsTest` (29), `ConfigOrderTest` (10), parts of `ConfigDirectoryTest`
(encoding, BOM, name scan) and `JsonSyntaxTest` (22) by reading the PHP test sources in the repo, with `ConfigFactory`
fixtures re-expressed as small JSON strings in C#. They are available now, so **M1 can start before the golden
files arrive**.

### 12.2 Comparison levels

| Level | Compares | Used for |
|---|---|---|
| L1 semantic | `Canonical` equality of the C# final view and `golden/final` (key order ignored, `5` equals `5.0`, additive lists as sets as `ConfigComparator` does) | The primary gate for the merge on all six configs |
| L2 ordered | same, plus key order (after `ConfigOrder`) and list order | Merge order bugs |
| L3 bytes | `FinalConfigWriter` output equals `golden/final` bytes | Settles the number-text question. Working hypothesis (yours): `1.0` stays `1.0`. Counter-evidence in the PHP code: `ConfigOrder` writes whole floats as ints and `ConfigOrderTest` asserts `1.0` -> `1` for final and normalized configs. The writer has the option; the first golden `final/` file decides, and the other setting is deleted. Region and generic files always keep the number text as written, whatever the answer. |
| R1 round trip | open and save without a change gives identical bytes, for every generic and region file in `golden/split` | Reader/writer exactness (R-SAVE-5) |

**Resolved (golden run, config-tools 6.0.5-pre).** The final configs contain no `1.0`: whole floats are written as integers
(the PHP `ConfigOrderTest` is right). The normalized and split files have none either, because normalize already
converts them. So the C# final writer writes whole floats as ints, and region/generic files keep the text they have.
All six finals are byte-identical to the C# merge output (L1, L2 and L3), and all seven split files round-trip byte for
byte (R1).

### 12.3 Unit tests ported or written for phase 1

From `tests.md`: all merge rules in the table of 2.2, one test each at least; parents (missing, ambiguous naming both
paths, loop, 8 levels fine and 9 too deep, not generic with layer index, invalid name, a *config* with the name of a
parent is no parent); detection (copilot task section 4 table, incl. the mixed case and the BOM); the `ShapeConverter`
tests of copilot task section 9 (they are specified there, I will implement them as written); writer and reader
(U+2028, control characters, `0.0`, exponent forms, empty `{}` / `[]`, case-different keys, duplicate keys, numeric
keys never become arrays).
Property-style tests: for every region in `golden/split`, for every leaf path of the **final** view, `ResetValue`
then `SetValue(original)` returns the region document to its original text; `SetValue(inheritedValue)` on an inherited
leaf leaves the document unchanged.

### 12.4 Acceptance, mapped to the requirements' scenarios

The requirements' scenarios that apply in phase 1 and the test that proves each:

| Scenario | Proof |
|---|---|
| 1 each of six opens to the same final config | L1 on all six (and L2/L3 when settled) |
| 2 open, save, same file | R1 |
| 3 one inherited layer field changed: stripped differs by exactly one key | command test + diff of the document |
| 4 reset removes the key | command test |
| 5 simulation set to none writes `null`, final has `null` | command + merge test |
| 6 unknown `simulation_settings` key survives | writer test + UI test of "Other fields" |
| 7 override one layer property: item with `property_name`, only differing fields | `OverrideProperty` test |
| 8 add a layer from generic, add a region-only layer | M5 tests (rename/remove references are phase 2) |
| 11 raster layer without width/height | Issue from the catalog rule, M4 |
| 14 largest config: open, change one value, save in under 2 s | benchmark test on `Western_Baltic` (1.7 MB) |

Scenarios 9, 10, 12, 13, 15 to 22 need a parent change, generic editing, legacy files, uploads, or the tools download;
they are not phase 1.

---

## 13. Milestones

| | Deliverable | Done when |
|---|---|---|
| **M1 Core** | `Json` (both writers), `Parents`, `Merge` with provenance (region mode and generic mode), `FinalConfigWriter`, `ShapeConverter`, `ScribanTemplateGenerator`; xUnit | All ported PHP unit cases pass. The Scriban sample pair passes. When the golden files exist: L1 passes on all six, R1 passes on all generated files. |
| **M2 Folder store and tree** | `IConfigStore` + File System Access implementation; `ConfigSet`; the tree with classification (including the template badge), duplicate-name warning, "used by" view for generics; open file then folder | Open a folder of about 340 files without blocking the UI; a split folder shows regions, generics, other and invalid files with reasons; a legacy file and a template are listed and openable. |
| **M3 Column view, read-only** | Columns, editors in read-only mode, chips, generic value next to overridden, Issues tab (merge issues + parent problems), Scriban groups in the catalog | Any region of the golden set shows labels that agree with an independent computation of "region key in pool?" for every leaf. `NS_Basic.json` opens with its Scriban groups. |
| **M4 Editing and saving** | Commands, undo, Set/Reset/None, list copy-on-write, `layer_info_properties` override, **generic editing with impact check, pruning on save of a region**, save with verification and the severity rules, Scriban file write for templates plus the message "Scriban file has been created: <path>. Feed it with an export from Ecopath's MSP Tools." (D19), external-change check | Scenarios 2 to 7 and 14 pass; editing a generic relabels an open region and the region save removes the overrides that became equal; a template saves its sidecar byte-identical to the sample; open/edit/save on a real folder works in Chrome and Edge on Windows. |
| **M5 New region and add layer** | New region dialog, template slots, *add layer*, region-only layer, remove, reorder; *New template* | A new region built only through the UI merges (PHP `merge`) without errors once required fields are filled. |
| **M6 Fallback** | Non-Chromium warning, `webkitdirectory` read-only, zip download (JSON and sidecar) | Opens and zips in Firefox. |

After phase 1: validation (schema port or API), reference finder and rename/delete (including renaming a generic layer
across regions), the full diff of the impact check, the API, the desktop host.

---

## 14. Decisions

**Decided by you (3 December):**

| # | Decision |
|---|---|
| D1 | Generic configs are editable; editing writes to the generic file. A region only relabels, and its redundant overrides are removed on save (section 7A). |
| D4 | Errors block the save, warnings do not (section 8.4; I classified the issues, please check the table). |
| D9 | Scriban support is required, only in the editor (section 8A). |
| D11 | Working hypothesis `1.0`; the golden files decide (12.2). |

**Still open**, recommendation first:

| # | Question | Recommendation |
|---|---|---|
| **D2** | Region files are never re-sorted; only the final view and golden writer sort. | Keep file order (small diffs, round trip). |
| **D4a** | "Required region fields missing" in a new region: warning (can save while incomplete) or error (strict)? | Warning, section 8.4. |
| **D5** | Does anything in the server repository read `data_model_hash` (`git grep -n data_model_hash`)? Until then, SHA-256 of the file's own `datamodel` (8.3). | As proposed; if something compares it, tell me what it expects. |
| **D6** | A new region file: write the always-region layer keys on *add layer* from the generic layer's value (else `0`, `0.05`, `null`)? Required region fields = schema `datamodel.required` minus `restrictions`, `simulation_settings` and `dependencies` when the pool has them. | Yes to both; the first is verified against the golden split output. |
| **D8** | UI: plain Razor and CSS, no component library. | Yes. |
| **D10** | New keys in region files: layer keys by `LAYER_KEY_ORDER`, everything else appended. | OK, unless the splitter has a stable order you want followed. |
| **D12** | Layer *remove* and *reorder* in phase 1 (with the merge's unresolved-reference warnings); *rename* deferred. | Yes. |
| **D13** | New repo `MSPChallenge-Config-Editor`, .NET 10 LTS. | Yes. |
| **D14** | The sidecar is written only for templates that have at least one for-loop (as Unity). | **Confirmed.** |
| **D15** | The Scriban quirks (8A.4 table) are inherited by the port so that the output stays identical; the first-key marker and multi-item-list cases only warn. | **Decided: inherit.** Fix any one later with its own test. |
| **D16** | Where do templates live relative to the folder the editor opens: `MSPChallenge-Private/Scriban templates/` is opened as its own folder, separate from `ConfigFiles`. The editor only needs the include file next to the template. | **Confirmed.** |
| **D19** | Templates are recognised by `//scriban_*` fields only; the tree badge says *template*; the `.json.scriban` file is not looked at and never checked on open (no sidecar flag, no sidecar issues). | **Decided (10 December).** On save the file is written and the user is told where it is and that it feeds on an export from Ecopath's MSP Tools. (D18, the folder service, is in `docs/m2-folder-store.md`.) |
| **D20** | Scriban is edited in the split format (generic and region documents with `//scriban_*` fields, a `.json.scriban` written next to each on save); complete and legacy configs are read only. | **Decided (16 December)** (your proposal). |
| **D21** | The Scriban file of a document is generated from that document alone; EwE renders the Scriban files of the region and its parents and merges the rendered JSON into one complete config (split again with `app:config:strip --parent`). | **Decided (16 December).** |
| **D22** | A generic gets a Scriban file too (EwE asks for the parents of a region). | **Decided (16 December).** |
| **D23** | `//scriban_*` fields are always allowed and overridable in split files, outside the schema; the config tools reject them in the release folder. | **Proposed** (8B.4). |
| **D17** | Does EwE or `common_func.json.scriban` depend on the legacy shape of the template? | **Decided:** assumed not (EwE only processes the `.json.scriban`). The editor saves templates in the new shape (`MEL`/`SEL` moved inside `simulation_settings`); a legacy template is converted on save. *(Draft 3: superseded by D20, a legacy template is not edited, it is converted once by the split.)* `common_func.json.scriban` to be supplied later; until then the legacy shape is not kept. No "save legacy" switch. |

---

## 15. Risks

| Risk | Likelihood | Mitigation |
|---|---|---|
| The C# merge drifts from PHP | Medium | Port checklist (2.2), ported PHP unit tests, six golden configs at L1/L2/L3, phase 2 `verify` as second opinion; the port is one file per PHP file with the PHP names in comments (short, max 120 columns) |
| Catalog generation from Unity misses field types or enums | Medium | Unknown fields fall to `RawJsonField`; a test lists every key of the six configs and fails when a key is neither in the catalog nor expected to be unknown |
| File System Access API behaviour (permissions, unsupported on some profiles, no change events) | Medium | Capability checks, polling, read-only fallback, an explicit `StoreCapabilities` |
| Whole-tree classification of 340 files is slow | Low | Lazy, background, pre-test, size limit, only parse what a chain needs |
| Writer differs from PHP in an edge case (U+2028, `1.0e+25`, deep nesting) | Low | Targeted tests; R1 on every golden file; the verification re-read at save |
| Generic changes under an open region | Medium | Polling `lastModified`, reload prompt, pool cache keyed by file fingerprint |
| `layer_depth` ordering question (requirements Q7) turns out to need editor logic | Low | Nothing is sorted by the editor; revisit when answered |
| ~~The watcher re-splits the folder the editor edits~~ | n/a | Dropped: the split format is becoming the standard, also on the server |
| The Scriban port differs from Unity in an edge case that the sample does not cover | Medium | Reference implementation in Python, one test per quirk, sidecar comparison on open, the sample pair as the gate |
| A split file with a `//scriban_*` key reaches the release folder | Low | Template badge in the tree, template files in their own folder (D16), the tools reject the key in the release folder (8B.4) |
| A Scriban file is stale after a change outside the editor, or after a failed multi-file save | Medium | The message names the stale file; *Regenerate Scriban files* rewrites all (8B.3) |
| Saving templates in the new shape breaks EwE or the include scripts | Low | D17; the sidecar is regenerated, so it can be compared before and after |
| Include file can not be read in the single-file mode | Low | Ask for the folder; otherwise generation is off with a visible message |

---

## Appendix A. Layer fields (from `MetaData.cs`) and how the catalog describes them

| Key | Unity drawer | Encoding / notes |
|---|---|---|
| `layer_name` | string | always region; the caption of the layer row |
| `layer_geotype` | dropdown | `polygon, point, line, raster` |
| `layer_entity_value_max` | float? (hidden unless raster) | nullable |
| `layer_short`, `layer_category`, `layer_subcategory` | string | |
| `layer_download_from_geoserver` | bool | `Bool01`; always region |
| `layer_width`, `layer_height` | int (raster only) | not written on non-raster layers; a raster layer needs both |
| `layer_raster_material` | dropdown | `RasterBathymetry, RasterMELNew, RasterMELOld, RasterMELCustomizable, RasterPosNegative` |
| `layer_raster_filter_mode` | dropdown | **gone**; shown only if present in a file, never written on new content |
| `layer_raster_color_interpolation` | dropdown | `Linear, Point` |
| `layer_raster_pattern` | dropdown | `Default, MEL_pattern, MEL_pattern_dense, MEL_patten_dense2` (sic) |
| `layer_raster_minimum_value_cutoff` | float | default 0.05; always region |
| `layer_active, _selectable, _editable, _toggleable, _active_on_start, _green` | bool | `Bool01` |
| `layer_tooltip`, `layer_media` | string | |
| `layer_information` | string | **gone**; same treatment as filter mode |
| `layer_text_info` | object (nullable) | `property_per_state` dictionary of `Current/View/Edit` to string, `text_color` (colour), `text_size` (`XS..XL`), `zoom_cutoff`, `x`, `y`, `z` |
| `layer_states` | list | `{ state: ASSEMBLY/ACTIVE/DISMANTLE, time }` |
| `layer_editing_type` | dropdown | `EnumEmptyAsNone`: `none, cable, transformer, socket, sourcepoint, sourcepolygon, sourcepolygonpoint, multitype, protection, multitypesourcepolygon` |
| `layer_special_entity_type` | dropdown | `Default, ShippingLine` |
| `layer_depth` | int | |
| `layer_property_as_type` | string | always region |
| `layer_type` | dictionary int to type | numeric keys, numeric order; type fields in `LayerTypeData` |
| `layer_info_properties` | list keyed by `property_name` | additive |
| `layer_tags` | list of data-source strings | from `layer_tags.txt` |

`LayerTypeData` (polygon/line/point visuals, approval, `displayName`, `value`, `map_type`) is about 40 fields; the
generator reads it from `MetaData.cs`.

## Appendix B. Catalog generation

A one-off tool (Roslyn syntax walk of the Unity `Data/*.cs`) emits `FieldCatalog.generated.cs`:

- Scriban bases: classes that derive from `ScribanForLoopData` (item form: `MetaData`) or `ScribanForLoopsData`
  (container form: `MELData`, `PolicyFiltersData`, `MELEcologyCategoryData`, `FleetInfo`) get the two groups of 8A.3;
  `DataModel.scriban_include_file` and `FleetData.comment` (`//comment`, caption of a fleet) are normal fields with a
  `//` JSON name;
- types: `DataModel, PolicySettings, FishingPolicySettings, FleetInfo, FleetData, MetaData, LayerTextInfoData,
  LayerStateData, LayerTypeData, LayerInfoPropertiesData, CELData, SELData (+ 15 nested), MELData, RELData,
  PlanData, DependenciesData (HEBGraphData), ExpertiseData, ObjectiveData, RestrictionData`;
- per field: JSON name (from the field or `[JsonProperty]`), label, `InfoText`, drawer kind, nullable, priority,
  encoding (from `[JsonConverter]`), enum values, `HideIfValue`, data source file, reference path, caption path
  (`GetNameFromContent`), spacer titles (the "General Settings" groups);
- it is regenerated on demand, committed, and reviewed as a diff. Hand edits go in a separate `catalog.overrides.json`
  so a regeneration never loses them.

## Appendix C. Unity constraints (for phase 2 validation)

`era_planning_realtime`: error below 5, warning below 9; `SELRestrictionLayerExceptionsData.layer_name`: regex
`\b\s?\b` (warning/error as registered); unique Scriban for-loop element names; Scriban include file must exist;
a data-source constraint (item must be in the list) exists; min/max/range constraints with references (`MinConstraintRef`, ...)
are defined but several are commented out. The JSON schema (about 60 KB, draft-07, 6 descriptions, no enums) is the
phase 2 validator, plus the raster width/height rule.

## Appendix D. Facts about the six pinned configs (measured here)

All six are in the **legacy** shape (`CEL/SEL/MEL` directly in `datamodel`), none has a BOM, sizes 174 KB to 1.7 MB
(`Western_Baltic` 1.7 MB, 112 layers; `North_Sea` 1.4 MB, 94 layers; the Mozambique channel has `SEL: null`),
`restrictions` is an object in all six, `layer_active` is `1` (a number), `edition_colour` is `#7ECEFDFF`,
`layer_editing_type` is `""`, metadata has the five fields with `errors` a number and `date_modified` like
`31/08/2026`. Two have keys that differ only in case. Their SHA-256 equal `ConfigFixtures::CHECKSUMS`.
