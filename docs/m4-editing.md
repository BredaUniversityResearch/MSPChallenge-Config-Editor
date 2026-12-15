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
