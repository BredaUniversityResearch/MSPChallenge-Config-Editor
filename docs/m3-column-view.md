# M3: read-only column view

Select a classified file in the tree: it opens in three tabs.

- **Overview**: the file details from M2.
- **Columns**: top-level keys first (`datamodel` is opened), selecting a row opens its content in the next column.
- **Issues (n)**: merge issues and parent problems; click one to open its path in the columns.

Chips (only for configs with a generic parent): `generic`, `overridden` (region value differs), `= generic`
(region value equals generic, also an info issue), `region` (only in the region), `none` (null in the region,
shown as a NULL cell). Containers show how many values below them are changed. An overridden value shows
`generic: <value>` next to it. Keys starting with `//scriban_` are grouped under "Scriban (editor only)".

## Manual test
1. Open a folder with a generic and a region config; select the region: chips and generic values appear.
2. Select the generic: no chips.
3. Select `NS_Basic.json` (template): the Scriban group is shown.
4. Select a region whose parent is missing: Issues tab shows an error, the document is still shown.
5. Click an issue with a path: the columns jump to it.
6. Select a legacy file: info issue `legacy_shape`, content shown in the new shape.
