#nullable enable
using System;
using Godot;
using Godot.Collections;

namespace RunSaveKit;

/// <summary>
/// One versioned save file: written atomically, optionally encrypted, and recovered from
/// rather than crashed on when it turns out to be unreadable.
/// </summary>
/// <remarks>
/// The payload is a Godot <see cref="Dictionary"/> — whatever your game puts in it. This module
/// owns the file, the version stamp and the failure handling; it never looks inside.
/// <para>
/// <b>There is no default encryption key and there will never be one.</b> A key compiled into a
/// shipped game is a key your players have. If you pass one it must come from somewhere the
/// build can supply it and a repository cannot — and if you would rather not carry that, pass
/// none and write plaintext honestly. See the README.
/// </para>
/// </remarks>
public sealed class SaveSlot
{
    private static bool _liveMarkerPrinted;
    /// <summary>Key the version stamp is written under. Reserved — do not use it in a payload.</summary>
    public const string VersionKey = "__save_version";

    private readonly string _path;
    private readonly byte[]? _key;
    private readonly int _version;
    private readonly Func<int, Dictionary, Dictionary?>? _migrate;

    /// <summary>
    /// Creates a slot.
    /// </summary>
    /// <param name="path">
    /// Full path including filename — typically under <c>user://</c>. Supplied by the caller
    /// rather than built here, because a module must not decide where a game keeps its files.
    /// </param>
    /// <param name="version">Current save-format version. Bump it when the payload shape changes.</param>
    /// <param name="encryptionKey">
    /// Key bytes, or null for plaintext. Godot's encrypted file access wants 32 bytes; shorter
    /// or longer keys are accepted by this module and passed through as given.
    /// </param>
    /// <param name="migrate">
    /// Optional upgrade hook, called as <c>migrate(fileVersion, payload)</c> when the file is
    /// older than <paramref name="version"/>. Return the upgraded payload, or null to reject
    /// the save. Without it, an older save loads as <see cref="LoadOutcome.VersionTooOld"/>.
    /// </param>
    public SaveSlot(
        string path,
        int version = 1,
        byte[]? encryptionKey = null,
        Func<int, Dictionary, Dictionary?>? migrate = null)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("save path required", nameof(path));
        if (!_liveMarkerPrinted)
        {
            _liveMarkerPrinted = true;
            GD.Print("[RunSaveKit] live");
        }
        _path = path;
        _version = version;
        _key = encryptionKey;
        _migrate = migrate;
    }

    /// <summary>Where this slot writes. Useful for logging and for tests.</summary>
    public string Path => _path;

    /// <summary>True when a save file exists. Says nothing about whether it can be read.</summary>
    public bool Exists() => FileAccess.FileExists(_path);

    /// <summary>Deletes the save if present. Returns true if a file was removed.</summary>
    public bool Delete()
    {
        if (!FileAccess.FileExists(_path)) return false;
        var error = DirAccess.RemoveAbsolute(_path);
        if (error != Error.Ok)
        {
            Log.Warn($"could not delete '{_path}': {error}");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Writes the payload, stamping it with the current version.
    /// </summary>
    /// <remarks>
    /// Written to a temporary file and renamed into place, so a crash or a power cut during the
    /// write cannot leave a half-written save. Writing straight to the destination — as the
    /// source system did — means the moment of highest risk is also the moment the player's
    /// only copy is destroyed.
    /// </remarks>
    /// <returns>True when the save landed.</returns>
    public bool Save(Dictionary payload)
    {
        if (payload is null) throw new ArgumentNullException(nameof(payload));

        // Shallow copy so stamping the version does not mutate the caller's dictionary.
        var stamped = payload.Duplicate(deep: false);
        stamped[VersionKey] = _version;
        var json = Json.Stringify(stamped);
        var temporary = _path + ".tmp";

        try
        {
            using var file = Open(temporary, FileAccess.ModeFlags.Write);
            if (file is null)
            {
                Log.Warn($"could not open '{temporary}' for writing: {FileAccess.GetOpenError()}");
                return false;
            }
            file.StoreString(json);
            file.Close();
        }
        catch (Exception ex)
        {
            Log.Warn($"failed writing '{temporary}': {ex.Message}");
            return false;
        }

        // Rename over the destination. Godot's rename replaces an existing file.
        var error = DirAccess.RenameAbsolute(temporary, _path);
        if (error == Error.Ok) return true;

        Log.Warn($"could not move '{temporary}' into place: {error}");
        DirAccess.RemoveAbsolute(temporary);
        return false;
    }

    /// <summary>
    /// Reads the payload.
    /// </summary>
    /// <param name="payload">The loaded payload, or null on any failure.</param>
    /// <param name="discardOnFailure">
    /// Delete the file when it turns out to be unreadable, corrupt or unmigratable. On by
    /// default: a save that cannot be read will not become readable, and leaving it in place
    /// means the player is offered a Continue button that fails every time they press it.
    /// </param>
    public LoadResult TryLoad(out Dictionary? payload, bool discardOnFailure = true)
    {
        payload = null;

        if (!FileAccess.FileExists(_path))
            return new LoadResult(LoadOutcome.Missing, 0, false);

        string json;
        using (var file = Open(_path, FileAccess.ModeFlags.Read))
        {
            if (file is null)
            {
                // Almost always the wrong key — which is what a save from another build,
                // or a rotated key, looks like from here.
                Log.Warn($"could not open '{_path}': {FileAccess.GetOpenError()}");
                var wiped = discardOnFailure && Delete();
                return new LoadResult(LoadOutcome.Unreadable, 0, wiped);
            }
            json = file.GetAsText();
        }

        var parsed = Json.ParseString(json);
        if (parsed.VariantType != Variant.Type.Dictionary)
        {
            Log.Warn($"save at '{_path}' is not a dictionary");
            var wiped = discardOnFailure && Delete();
            return new LoadResult(LoadOutcome.Corrupt, 0, wiped);
        }

        var loaded = parsed.AsGodotDictionary();
        var fileVersion = loaded.TryGetValue(VersionKey, out var stamped) ? (int)stamped : 0;

        if (fileVersion == _version)
        {
            payload = loaded;
            return new LoadResult(LoadOutcome.Loaded, fileVersion, false);
        }

        if (fileVersion > _version)
        {
            // Never wipe a newer save by default: the player may simply have launched an older
            // build, and deleting it would destroy a run their current build can still read.
            Log.Warn($"save at '{_path}' is version {fileVersion}, newer than {_version}");
            return new LoadResult(LoadOutcome.VersionTooNew, fileVersion, false);
        }

        if (_migrate is null)
        {
            Log.Warn($"save at '{_path}' is version {fileVersion}, older than {_version}, and no migrator is registered");
            var wiped = discardOnFailure && Delete();
            return new LoadResult(LoadOutcome.VersionTooOld, fileVersion, wiped);
        }

        var migrated = _migrate(fileVersion, loaded);
        if (migrated is null)
        {
            Log.Warn($"migrator rejected the version {fileVersion} save at '{_path}'");
            var wiped = discardOnFailure && Delete();
            return new LoadResult(LoadOutcome.VersionTooOld, fileVersion, wiped);
        }

        payload = migrated;
        return new LoadResult(LoadOutcome.Migrated, fileVersion, false);
    }

    private FileAccess? Open(string path, FileAccess.ModeFlags mode) =>
        _key is null
            ? FileAccess.Open(path, mode)
            : FileAccess.OpenEncrypted(path, mode, _key);
}
