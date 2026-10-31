# RunSaveKit (Godot C# addon)

A versioned save slot for Godot 4 / C#: written atomically, optionally encrypted,
migrated forward, and recovered from rather than crashed on when it turns out to
be unreadable.

Dependency-free — only `using Godot` and `System`.

## Files

| File | Role |
|------|------|
| `SaveSlot.cs` | `SaveSlot` — the file, the version stamp, the failure handling. |
| `SaveOutcome.cs` | `LoadOutcome` and `LoadResult`. |
| `Log.cs` | Minimal `GD.PushWarning` shim, tagged `[RunSaveKit]`. |

## About the encryption key

**This module has no default key and never will.**

A key compiled into a shipped game is a key your players have — it is in the
binary, and finding it is a five-minute job with a hex editor. Encryption keeps a
save honest against casual editing; it is not a secret, and treating it as one is
how a "secret" ends up in version control.

So `SaveSlot` takes the key as a parameter with no default. Your options, in
order of preference:

1. **Pass none.** `new SaveSlot(path, version)` writes plaintext JSON. Honest,
   debuggable, and exactly as secure as an obfuscated key against anyone who
   cares.
2. **Inject at build time** — a generated source file, an environment variable
   read by your build script, a CI secret. `BuildIdKit` does the same trick for
   the git hash.
3. **Hardcode it anyway**, having decided casual save-editing is worth stopping
   and you accept the key is public. If you do, at least keep it in one named
   constant so rotating it is one edit.

What you should not do is what the source project did: hardcode it, in three
separate files, and commit it. See **Provenance**.

## Install

```bash
git submodule add -b stitchability git@repo.billbert.co:yalt/RunSaveKit.git addons/RunSaveKit
```

## Wiring

Then use it:

```csharp
using Godot;
using Godot.Collections;
using RunSaveKit;

public partial class Main : Node
{
    public override void _Ready()
    {
        var slot = new SaveSlot("user://run_save.dat", version: 1);   // prints "[RunSaveKit] live" on first construction
        slot.Save(new Dictionary { ["wave"] = 1 });
        var result = slot.TryLoad(out var payload);
        GD.Print(result.Outcome);   // Loaded
    }
}
```

Running the game prints `[RunSaveKit] live` once.

There is no autoload and no setup call. The marker prints the first time a `SaveSlot` is constructed in the process.

## API

```csharp
using RunSaveKit;
using Godot.Collections;

var slot = new SaveSlot(
    path: "user://run_save.dat",
    version: 3,
    encryptionKey: null,                       // see above
    migrate: (fromVersion, data) =>
    {
        if (fromVersion < 2) data["heat"] = 0f;         // field added in v2
        if (fromVersion < 3) data["wave"] = (int)data["level"];
        return data;                                     // or null to reject
    });

// Save.
slot.Save(new Dictionary { ["wave"] = 12, ["health"] = 68f });

// Load.
var result = slot.TryLoad(out var payload);
switch (result.Outcome)
{
    case LoadOutcome.Loaded:
    case LoadOutcome.Migrated:  RestoreRun(payload!); break;
    case LoadOutcome.Missing:   StartNewRun(); break;
    default:
        if (result.Discarded) TellPlayerTheirSaveWasLost(result.Outcome);
        StartNewRun();
        break;
}
```

## Design notes

**Writes are atomic.** The payload goes to `<path>.tmp` and is renamed into place.
Writing straight to the destination — as the source did — means the moment of
highest risk is also the moment the player's only copy is destroyed. A crash
mid-write then costs the run.

**Unreadable saves are discarded by default.** A save that cannot be read will not
become readable, and leaving it there means the player is shown a Continue button
that fails every time they press it. `discardOnFailure: false` turns it off if you
would rather keep the file for diagnosis.

**A newer save is never discarded**, even with discarding on. The player may
simply have launched an older build; deleting it would destroy a run their current
build can still read. That case returns `VersionTooNew` and leaves the file alone.

**`LoadResult.Discarded` is surfaced, not silent.** A player losing a run deserves
to be told, and a developer needs to know a bad save is already gone before going
looking for it.

**The wrong key looks like `Unreadable`.** That is also what a rotated key and a
save from another build look like — worth knowing when you read the outcome.

**Saving does not mutate your dictionary.** The version stamp goes on a shallow
copy. `SaveSlot.VersionKey` is reserved; do not use it in a payload.

**Paths are yours.** The module never builds a path or assumes `user://`, per the
library's rule against hardcoded locations.

## Porting caveats

Coupling-cut of `Astracide/Autoload/RunPersistence/` (1,303 lines, 2 files).

- **`RunSaveData` (1,039 lines) was left behind in full.** It is `ToDictionary` /
  `FromDictionary` plus serializers for `BaseModule`, `GeneratedWeaponResource`,
  `ShopItem` and world-item `Node3D`s — 24 fields of Astracide's run state. That
  is the game's save *schema*; this module is the save *file*.
- **`GatherState` was left behind.** It reads `GameManager`, `StatTracker`,
  `ShopManager` and the player to assemble the payload. Assembling is yours;
  hand the result to `Save`.
- **`DemoPersistence.TagSaveData` / `ValidateSaveData` → the version stamp and
  `LoadOutcome`.** The source tagged saves so a demo build could refuse a full-game
  save, then wiped on mismatch. Generalised to a version integer with a migration
  hook, which covers that case and the ordinary one.
- **The hardcoded key became a required parameter.** See above.
- **Direct writes became atomic ones.** New behaviour, not a port.
- **Migration is new.** The source had no path forward from an old save: any
  mismatch wiped. A `migrate` hook means a shipped game can add a field without
  destroying every run in progress.
- **`static` class → instance.** `RunPersistence` was static with one hardcoded
  filename, so a second save slot was impossible. Autosaves, manual slots and
  per-profile saves all want more than one.

## Provenance

Extracted from `Astracide/Autoload/RunPersistence/`, catalogued as B7. It also
composes with `CATALOG.md`'s rank-10 "atomic versioned save/load" row, which was
listed separately — the container format and the schema turned out to be the same
extraction seen from two sides, and this module is the container half.

⚠ **Security note for the host project, not for this module.** `RunPersistence.cs:8`
declares a hardcoded 32-character `ENCRYPTION_KEY` as a `const string`. That is a
**third** location beyond the two already recorded in
`docs/superpowers/OPEN-ITEMS.md` (`BugReportService.cs:13-14` and
`Autoload/StatTracker/StatTracker.cs:14`). No value from any of the three has been
reproduced in this module, its demo, its README or its history. Astracide's remote
is a private Forgejo rather than public GitHub, which limits the exposure, but all
three want rotating and the run-save key in particular means every existing save
file is readable by anyone with the repository.
