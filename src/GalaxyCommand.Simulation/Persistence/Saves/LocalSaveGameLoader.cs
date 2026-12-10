using System.Globalization;
using System.Text.Json;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

public enum LocalSaveFailureKind
{
    Unavailable,
    StorageAccess,
    Unreadable,
    UnsupportedVersion,
    UpgradeFailed,
    InvalidCheckpoint,
    IncompatibleRuntimePolicy,
    IncompatibleContent,
    Unexpected,
    StaleRevision,
}

public sealed record LocalSaveFailure(LocalSaveFailureKind Kind, string Code, string Path)
{
    /// <summary>Gets the diagnosed load failure when its content cause is known.</summary>
    public SaveContentFailure? Content { get; init; }
}

public sealed record LocalSaveSlot(string SlotId, string? DisplayName, string? CapturedAtUtc,
    string? RevisionToken, LocalSaveFailure? Failure)
{
    public bool IsAutosave => LocalSaveGameLoader.IsAutosaveSlot(SlotId);
}

public sealed record LocalSaveDiscovery(IReadOnlyList<LocalSaveSlot> Slots, LocalSaveFailure? Failure);

public sealed record LocalSavedGame(GameSession Session, PrincipalId PlayerPrincipalId, CommandSource PlayerCommandSource,
    ResolvedContentSet Content, IReadOnlyList<StaticGalaxyLayoutEntry>? GalaxyLayout);

public sealed record LocalSaveLoadResult(LocalSavedGame? Game, LocalSaveFailure? Failure, bool BackupAvailable);

public sealed record LocalManualSaveResult(LocalSaveSlot? Slot, LocalSaveFailure? Failure, LocalSaveSlot? CurrentSlot,
    LocalSaveFailure? MetadataFailure = null)
{
    public bool IsSuccess => Slot is not null;
}

public sealed record LocalAutosaveResult(LocalSaveSlot? Slot, LocalSaveFailure? Failure, LocalSaveFailure? CleanupFailure = null,
    LocalSaveFailure? MetadataFailure = null)
{
    public bool IsSuccess => Slot is not null;
}

/// <summary>Provides desktop save discovery, manual and automatic commits, and explicit restore.</summary>
public sealed class LocalSaveGameLoader
{
    private static readonly SaveJsonLimits Limits = new(16_777_216, 128, 65_536, 100_000);
    private static readonly string[] AutosaveSlots = Enumerable.Range(1, 20)
        .Select(index => "autosave-" + index.ToString("00", CultureInfo.InvariantCulture)).ToArray();
    private static readonly object CommitGate = new();
    private readonly SaveFileStore _files;
    private readonly IReadOnlyDictionary<PackageId, string> _packageDirectories;

    public LocalSaveGameLoader(string saveDirectory, IReadOnlyDictionary<PackageId, string> packageDirectories)
    {
        ArgumentNullException.ThrowIfNull(packageDirectories);
        _files = new SaveFileStore(saveDirectory, Limits, GameSessionSaveCodec.Migrations);
        _packageDirectories = new Dictionary<PackageId, string>(packageDirectories);
    }

    /// <summary>Lists primary slot metadata and revision tokens without restoring any sessions.</summary>
    public LocalSaveDiscovery Discover(bool includeAutosaves = true)
    {
        (string[] slots, SaveFormatFailure? failure) = _files.DiscoverPrimarySlots();
        if (failure is not null)
            return new([], Describe(failure));

        return new(Array.AsReadOnly(slots.Where(slot => includeAutosaves || !IsAutosaveSlot(slot)).Select(DiscoverSlot).ToArray()), null);
    }

    /// <summary>Commits one timestamp-named autosave before evicting any surplus automatic slots.</summary>
    public LocalAutosaveResult SaveAutosave(GameSession session, int retention, DateTimeOffset capturedAtUtc, string producer)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (retention < 1 || retention > AutosaveSlots.Length)
            throw new ArgumentOutOfRangeException(nameof(retention));

        // Rotation selection, publication, and pointer updates share one local commit order.
        lock (CommitGate)
        {
            (string[] slots, SaveFormatFailure? failure) = _files.DiscoverPrimarySlots();
            if (failure is not null)
                return new(null, Describe(failure));

            LocalSaveSlot[] existing = slots.Where(IsAutosaveSlot).Select(DiscoverSlot)
                .OrderBy(slot => ReadCaptureTimestamp(slot.CapturedAtUtc))
                .ThenBy(slot => slot.SlotId, StringComparer.Ordinal).ToArray();
            bool rotate = existing.Length >= retention;
            string slotId = rotate ? existing[0].SlotId
                : AutosaveSlots.First(id => !slots.Contains(id, StringComparer.OrdinalIgnoreCase));
            LocalManualSaveResult written = CommitSave(session, null, capturedAtUtc, producer, slotId, createOnly: !rotate);
            if (written.Slot is not { } slot)
                return new(null, written.Failure);

            LocalSaveFailure? cleanupFailure = null;
            foreach (LocalSaveSlot surplus in existing.Skip(1).Take(existing.Length - retention))
            {
                if (_files.DeleteAutosave(surplus.SlotId) is { } deleteFailure)
                    cleanupFailure ??= Describe(deleteFailure);
            }

            return new(slot, null, cleanupFailure, written.MetadataFailure);
        }
    }

    /// <summary>Finds the latest committed slot without restoring its session or substituting a backup.</summary>
    public LocalSaveSlot? FindLastCommittedSave()
    {
        if (ReadLastCommit() is { } remembered)
        {
            LocalSaveSlot primary = DiscoverSlot(remembered.SlotId);
            return primary.Failure is null ? primary : primary with
            {
                DisplayName = remembered.DisplayName,
                CapturedAtUtc = remembered.CapturedAtUtc,
            };
        }

        return Discover().Slots.Where(slot => slot.Failure is null)
            .OrderByDescending(slot => ReadCaptureTimestamp(slot.CapturedAtUtc))
            .ThenBy(slot => slot.SlotId, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    internal static bool IsAutosaveSlot(string slotId) => AutosaveSlots.Contains(slotId, StringComparer.OrdinalIgnoreCase);

    /// <summary>Captures a completed checkpoint into a new, independently named manual slot.</summary>
    public LocalManualSaveResult SaveNew(GameSession session, string? displayName, DateTimeOffset capturedAtUtc, string producer) =>
        CommitSave(session, displayName, capturedAtUtc, producer, Guid.NewGuid().ToString("N"), createOnly: true);

    /// <summary>Overwrites only the primary revision that was selected and confirmed.</summary>
    public LocalManualSaveResult Overwrite(GameSession session, LocalSaveSlot target, string? displayName,
        DateTimeOffset capturedAtUtc, string producer)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.IsAutosave)
            return new(null, new(LocalSaveFailureKind.Unavailable, SaveFormatFailureKind.InvalidSlot.ToString(), "$.slotId"), null);
        if (target.RevisionToken is null)
            return RevisionConflict(target.SlotId);
        return CommitSave(session, displayName, capturedAtUtc, producer, target.SlotId, createOnly: false, target.RevisionToken);
    }

    /// <summary>Publishes the authoritative save before updating the optional Continue pointer.</summary>
    private LocalManualSaveResult CommitSave(GameSession session, string? displayName, DateTimeOffset capturedAtUtc,
        string producer, string slotId, bool createOnly, string? expectedRevision = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        try
        {
            CheckpointResult<GameSessionCheckpoint> capture = session.CaptureCheckpoint();
            if (capture.Failure is { } captureFailure)
                return new(null, Describe(captureFailure), null);

            var metadata = new GameSessionSaveMetadata(Guid.NewGuid(), capturedAtUtc, producer, displayName);
            CheckpointResult<InertSaveDocument> encoded = GameSessionSaveCodec.Encode(capture.Value!, metadata, Limits);
            if (encoded.Failure is { } encodeFailure)
                return new(null, Describe(encodeFailure), null);

            InertSaveDocument document = encoded.Value!;
            lock (CommitGate)
            {
                SaveWriteResult write = _files.Commit(slotId, document, createOnly, expectedRevision, includeRevision: true,
                    preserveOrphanBackup: IsAutosaveSlot(slotId));
                if (write.Failure is { Kind: SaveFormatFailureKind.StaleRevision })
                    return RevisionConflict(slotId);
                if (write.Failure is { } writeFailure)
                    return new(null, Describe(writeFailure), null);

                JsonElement root = document.Root;
                var pointer = new LastCommittedSave(slotId, root.GetProperty("displayName").GetString()!,
                    root.GetProperty("capturedAtUtc").GetString()!);
                SaveFormatFailure? metadataFailure = _files.PublishLastCommit(JsonSerializer.SerializeToUtf8Bytes(pointer));
                return new(new(slotId, pointer.DisplayName, pointer.CapturedAtUtc, write.RevisionToken, null), null, null,
                    metadataFailure is null ? null : Describe(metadataFailure));
            }
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException
            or UnauthorizedAccessException or AggregateException)
        {
            return new(null, new(LocalSaveFailureKind.Unexpected, CheckpointFailureKind.UnexpectedFailure.ToString(), "$"), null);
        }
    }

    private sealed record LastCommittedSave(string SlotId, string? DisplayName, string? CapturedAtUtc);

    /// <summary>Rejects unreadable or invalid bookkeeping without preventing a later scan of primary saves.</summary>
    private LastCommittedSave? ReadLastCommit()
    {
        if (_files.ReadLastCommit() is not { } bytes) return null;
        try
        {
            LastCommittedSave? pointer = JsonSerializer.Deserialize<LastCommittedSave>(bytes);
            return pointer is not null && SaveFileStore.IsValidSlotId(pointer.SlotId)
                && (pointer.DisplayName is null || !string.IsNullOrWhiteSpace(pointer.DisplayName)
                    && pointer.DisplayName.Length <= Limits.MaximumStringLength)
                && (pointer.CapturedAtUtc is null || ReadCaptureTimestamp(pointer.CapturedAtUtc) is not null) ? pointer : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static DateTimeOffset? ReadCaptureTimestamp(string? timestamp) =>
        DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset value)
            && value.Offset == TimeSpan.Zero ? value : null;

    private LocalManualSaveResult RevisionConflict(string slotId)
    {
        LocalSaveSlot current = DiscoverSlot(slotId);
        return new(null, new(LocalSaveFailureKind.StaleRevision, SaveFormatFailureKind.StaleRevision.ToString(), "$.slotId"),
            current.RevisionToken is null ? null : current);
    }

    /// <summary>Restores the chosen file and admits its presentation data. The caller owns the session on success.</summary>
    public LocalSaveLoadResult Load(string slotId, bool useBackup = false)
    {
        SaveFileSelection selection = useBackup ? SaveFileSelection.Backup : SaveFileSelection.Primary;
        SaveReadResult read = _files.Load(slotId, selection);
        LocalSaveLoadResult Reject(LocalSaveFailure failure) => new(null, failure, !useBackup && _files.HasBackup(slotId));
        if (read.Failure is { } readFailure)
            return Reject(Describe(readFailure));

        InertSaveDocument document = read.Document!;
        CheckpointResult<SaveEnvelopeMetadata> metadata = GameSessionSaveCodec.ReadMetadata(document, Limits);
        if (metadata.Failure is { } metadataFailure)
            return Reject(Describe(metadataFailure));

        GameSession? pending = null;
        try
        {
            CheckpointResult<GameSession> restore = GameSessionSaveCodec.RestoreFromPackages(document, Limits, _packageDirectories);
            if (restore.Failure is { } restoreFailure)
                return Reject(Describe(restoreFailure));

            pending = restore.Value!;
            AuthoredSaveContent authored = pending.AuthoredContent!;
            IReadOnlyList<StaticGalaxyLayoutEntry>? layout = null;
            if (metadata.Value!.ScenarioIdentity is { } scenario)
            {
                CheckpointResult<IReadOnlyList<StaticGalaxyLayoutEntry>> recovered =
                    StaticNewGameLoader.RecoverSavedGalaxyLayout(scenario, authored, metadata.Value.RecordedScenarioPackageVersion);
                if (recovered.Failure is { } layoutFailure)
                    return Reject(Describe(layoutFailure));
                layout = recovered.Value;
            }

            var admitted = new LocalSavedGame(pending, pending.PlayerPrincipalId, pending.PlayerCommandSource, authored.Catalog, layout);
            pending = null;
            return new(admitted, null, false);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException
            or UnauthorizedAccessException or AggregateException)
        {
            return Reject(new(LocalSaveFailureKind.Unexpected, CheckpointFailureKind.UnexpectedFailure.ToString(), "$"));
        }
        finally
        {
            pending?.Dispose();
        }
    }

    /// <summary>Preserves a recognizable slot even when its current primary cannot supply display metadata.</summary>
    private LocalSaveSlot DiscoverSlot(string slotId)
    {
        SaveReadResult read = _files.Load(slotId, SaveFileSelection.Primary, includeRevision: true);
        if (read.Failure is { } readFailure)
            return new(slotId, null, null, read.RevisionToken, Describe(readFailure));

        CheckpointResult<SaveEnvelopeMetadata> metadata = GameSessionSaveCodec.ReadMetadata(read.Document!, Limits);
        if (metadata.Failure is { } metadataFailure)
            return new(slotId, null, null, read.RevisionToken, Describe(metadataFailure));
        return new(slotId, metadata.Value!.DisplayName, metadata.Value.CapturedAtUtc, read.RevisionToken, null);
    }

    private static LocalSaveFailure Describe(SaveFormatFailure failure) => new(failure.Kind switch
    {
        SaveFormatFailureKind.InvalidSlot or SaveFormatFailureKind.FileMissing => LocalSaveFailureKind.Unavailable,
        SaveFormatFailureKind.StorageAccess or SaveFormatFailureKind.SlotOccupied => LocalSaveFailureKind.StorageAccess,
        SaveFormatFailureKind.UnsupportedSchemaVersion => LocalSaveFailureKind.UnsupportedVersion,
        SaveFormatFailureKind.MigrationFailed => LocalSaveFailureKind.UpgradeFailed,
        _ => LocalSaveFailureKind.Unreadable,
    }, failure.Kind.ToString(), failure.Path);

    private static LocalSaveFailure Describe(CheckpointValidationFailure failure) => new(failure.Kind switch
    {
        CheckpointFailureKind.UnsupportedSchemaVersion => LocalSaveFailureKind.UnsupportedVersion,
        CheckpointFailureKind.InvalidCheckpoint => LocalSaveFailureKind.InvalidCheckpoint,
        CheckpointFailureKind.InvalidSchema => LocalSaveFailureKind.Unreadable,
        CheckpointFailureKind.IncompatibleRuntimePolicy => LocalSaveFailureKind.IncompatibleRuntimePolicy,
        CheckpointFailureKind.IncompatibleContent => LocalSaveFailureKind.IncompatibleContent,
        _ => LocalSaveFailureKind.Unexpected,
    }, failure.Content?.Code ?? failure.Kind.ToString(), failure.Path) { Content = failure.Content };
}
