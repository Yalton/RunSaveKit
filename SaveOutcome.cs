#nullable enable
namespace RunSaveKit;

/// <summary>Why a load succeeded or failed.</summary>
public enum LoadOutcome
{
    /// <summary>Loaded, and the version matched.</summary>
    Loaded = 0,

    /// <summary>Loaded after a migrator upgraded it from an older version.</summary>
    Migrated = 1,

    /// <summary>No save file exists. Not an error — a first run looks like this.</summary>
    Missing = 2,

    /// <summary>
    /// The file exists but could not be opened. Usually a wrong encryption key, which is what
    /// a save from a different build looks like.
    /// </summary>
    Unreadable = 3,

    /// <summary>Opened, but the contents are not a save — truncated, or not JSON.</summary>
    Corrupt = 4,

    /// <summary>Written by a newer version than this build understands.</summary>
    VersionTooNew = 5,

    /// <summary>An older version with no migrator registered to bring it forward.</summary>
    VersionTooOld = 6,
}

/// <summary>
/// What happened, and — when it went wrong — whether the file was deleted.
/// </summary>
/// <param name="Outcome">The result.</param>
/// <param name="Version">Version read from the file, or 0 when none could be read.</param>
/// <param name="Discarded">
/// True when the save file was deleted as part of handling this outcome. Surfaced rather than
/// silent: a player losing a run deserves to be told, and a developer needs to know a bad save
/// is gone before they go looking for it.
/// </param>
public readonly record struct LoadResult(LoadOutcome Outcome, int Version, bool Discarded)
{
    public bool Success => Outcome is LoadOutcome.Loaded or LoadOutcome.Migrated;
}
