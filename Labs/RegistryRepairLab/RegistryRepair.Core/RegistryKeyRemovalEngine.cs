namespace RegistryRepair.Core;

public sealed class RegistryKeyRemovalEngine
{
    private const int MaximumTreeDepth = 64;
    private const int MaximumTreeNodes = 4096;
    private readonly IRegistryKeyTreeBackend _backend;
    private readonly IRegistryKeyRemovalJournal _journal;
    private readonly IRegistryKeyRemovalFaultInjector _faults;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public RegistryKeyRemovalEngine(
        IRegistryKeyTreeBackend backend,
        IRegistryKeyRemovalJournal journal,
        IRegistryKeyRemovalFaultInjector? faults = null)
    {
        _backend = backend;
        _journal = journal;
        _faults = faults ?? NoRegistryKeyRemovalFaults.Instance;
    }

    public RegistryKeyRemovalCandidate CaptureCandidate(
        string ruleId,
        RegistryAddress address,
        string source,
        string reason)
    {
        RegistryAddress keyAddress = NormalizeKeyAddress(address);
        RegistryKeyTreeSnapshot tree = ReadExistingTree(keyAddress);
        return new RegistryKeyRemovalCandidate(
            ruleId,
            keyAddress,
            tree.Fingerprint(),
            source,
            reason);
    }

    public async Task<RegistryKeyRemovalResult> RemoveAsync(
        RegistryKeyRemovalCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RegistryAddress address = NormalizeKeyAddress(candidate.Address);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureNoBlockingTransactionAsync(address, cancellationToken).ConfigureAwait(false);
            RegistryKeyTreeSnapshot before = ReadExistingTree(address);
            if (!string.Equals(
                    before.Fingerprint(),
                    candidate.ObservedTreeFingerprint,
                    StringComparison.Ordinal))
                throw new RegistryRepairException(
                    "The registry key changed after the scan. Run the scan again before removing it.");

            var transaction = new RegistryKeyRemovalTransaction(
                Guid.NewGuid(),
                candidate.RuleId,
                address,
                before.DeepCopy(),
                RegistryKeyRemovalState.Prepared,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                candidate.Source,
                candidate.Reason,
                null);

            await _journal.SaveAsync(transaction, cancellationToken).ConfigureAwait(false);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                _backend.DeleteTree(address);
                _faults.AfterKeyDeletion(transaction);
                if (!IsTreeMissing(address))
                    throw new RegistryRepairException("Post-removal verification found the registry key.");

                transaction = transaction.WithState(RegistryKeyRemovalState.Committed);
                await _journal.SaveAsync(transaction, cancellationToken).ConfigureAwait(false);
                return new RegistryKeyRemovalResult(
                    true,
                    false,
                    transaction,
                    "Registry key removal verified.");
            }
            catch (SimulatedProcessTerminationException)
            {
                throw;
            }
            catch (Exception removalError)
            {
                bool rollbackSucceeded = TryRestoreAndVerify(
                    address,
                    transaction.Before,
                    out string rollbackDetail);
                transaction = transaction.WithState(
                    rollbackSucceeded
                        ? RegistryKeyRemovalState.RolledBack
                        : RegistryKeyRemovalState.RollbackFailed,
                    $"Removal failed: {removalError.Message} | {rollbackDetail}");
                await _journal.SaveAsync(transaction, CancellationToken.None).ConfigureAwait(false);
                return new RegistryKeyRemovalResult(
                    false,
                    rollbackSucceeded,
                    transaction,
                    rollbackSucceeded
                        ? "Removal failed; the complete registry tree was restored and verified."
                        : "Removal and rollback both failed. Manual recovery is required.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RegistryKeyRemovalUndoResult> UndoAsync(
        Guid transactionId,
        CancellationToken cancellationToken = default)
    {
        RegistryKeyRemovalTransaction transaction =
            await _journal.GetAsync(transactionId, cancellationToken).ConfigureAwait(false)
            ?? throw new RegistryRepairException("The removal history entry does not exist.");
        if (transaction.State != RegistryKeyRemovalState.Committed)
            throw new RegistryRepairException("Only a committed removal can be undone.");

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureNoBlockingTransactionAsync(
                transaction.Address,
                cancellationToken).ConfigureAwait(false);
            if (!IsTreeMissing(transaction.Address))
                throw new RegistryRepairException(
                    "The registry key was recreated after removal. Undo will not overwrite it.");

            transaction = transaction.WithState(RegistryKeyRemovalState.UndoPrepared);
            await _journal.SaveAsync(transaction, cancellationToken).ConfigureAwait(false);

            try
            {
                _backend.RestoreTree(transaction.Address, transaction.Before);
                RegistryKeyTreeSnapshot restored = ReadExistingTree(transaction.Address);
                if (!transaction.Before.ContentEquals(restored))
                    throw new RegistryRepairException("The restored registry tree does not match the backup.");

                transaction = transaction.WithState(RegistryKeyRemovalState.Undone);
                await _journal.SaveAsync(transaction, CancellationToken.None).ConfigureAwait(false);
                return new RegistryKeyRemovalUndoResult(
                    true,
                    transaction,
                    "Original registry tree restored and verified.");
            }
            catch (SimulatedProcessTerminationException)
            {
                throw;
            }
            catch (Exception undoError)
            {
                bool removalRestored = TryRestoreRemovedState(
                    transaction,
                    out string rollbackDetail);
                transaction = transaction.WithState(
                    removalRestored
                        ? RegistryKeyRemovalState.Committed
                        : RegistryKeyRemovalState.UndoFailed,
                    $"Undo failed: {undoError.Message} | {rollbackDetail}");
                await _journal.SaveAsync(transaction, CancellationToken.None).ConfigureAwait(false);
                return new RegistryKeyRemovalUndoResult(
                    false,
                    transaction,
                    removalRestored
                        ? "Undo failed; the removed state was restored and verified."
                        : "Undo and its rollback both failed. Manual recovery is required.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<RegistryKeyRemovalTransaction>> RecoverIncompleteAsync(
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<RegistryKeyRemovalTransaction> incomplete =
            await _journal.GetIncompleteAsync(cancellationToken).ConfigureAwait(false);
        var recovered = new List<RegistryKeyRemovalTransaction>(incomplete.Count);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (RegistryKeyRemovalTransaction pending in incomplete)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool restored = TryRecoverOriginal(
                    pending.Address,
                    pending.Before,
                    out string detail);
                RegistryKeyRemovalTransaction updated = pending.State switch
                {
                    RegistryKeyRemovalState.Prepared => pending.WithState(
                        restored
                            ? RegistryKeyRemovalState.Recovered
                            : RegistryKeyRemovalState.RollbackFailed,
                        detail),
                    RegistryKeyRemovalState.UndoPrepared => pending.WithState(
                        restored
                            ? RegistryKeyRemovalState.Undone
                            : RegistryKeyRemovalState.UndoFailed,
                        detail),
                    _ => throw new RegistryRepairException(
                        $"Unsupported incomplete removal state: {pending.State}."),
                };
                await _journal.SaveAsync(updated, CancellationToken.None).ConfigureAwait(false);
                recovered.Add(updated);
            }
        }
        finally
        {
            _gate.Release();
        }

        return recovered;
    }

    private RegistryKeyTreeSnapshot ReadExistingTree(RegistryAddress address)
    {
        int nodeCount = 0;
        return ReadExistingTree(address, 0, ref nodeCount);
    }

    private RegistryKeyTreeSnapshot ReadExistingTree(
        RegistryAddress address,
        int depth,
        ref int nodeCount)
    {
        if (depth > MaximumTreeDepth || ++nodeCount > MaximumTreeNodes)
            throw new RegistryRepairException("The registry tree exceeds the safe backup limits.");

        RegistryKeyReadResult keyRead = _backend.ReadKey(address);
        if (!keyRead.Success || keyRead.Snapshot is null)
            throw ReadFailure("Registry key read failed", keyRead.ErrorCode, keyRead.ErrorMessage);
        if (!keyRead.Snapshot.KeyExists)
            throw new RegistryRepairException("The registry key no longer exists.");

        RegistrySubKeyReadResult subKeyRead = _backend.EnumerateSubKeyNames(address);
        if (!subKeyRead.Success)
            throw ReadFailure(
                "Registry subkey enumeration failed",
                subKeyRead.ErrorCode,
                subKeyRead.ErrorMessage);
        if (!subKeyRead.KeyExists)
            throw new RegistryRepairException("The registry key changed during backup.");

        var children = new Dictionary<string, RegistryKeyTreeSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in subKeyRead.SubKeyNames)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || !children.TryAdd(
                    name,
                    ReadExistingTree(
                        address with { KeyPath = address.KeyPath + "\\" + name },
                        depth + 1,
                        ref nodeCount)))
                throw new RegistryRepairException("Registry subkey enumeration returned an invalid name.");
        }

        return new RegistryKeyTreeSnapshot(keyRead.Snapshot.DeepCopy(), children);
    }

    private bool IsTreeMissing(RegistryAddress address)
    {
        RegistryKeyReadResult read = _backend.ReadKey(address);
        if (!read.Success || read.Snapshot is null)
            throw ReadFailure("Registry key verification failed", read.ErrorCode, read.ErrorMessage);
        return !read.Snapshot.KeyExists;
    }

    private bool TryRestoreAndVerify(
        RegistryAddress address,
        RegistryKeyTreeSnapshot expected,
        out string detail)
    {
        try
        {
            RegistryKeyTreeSnapshot? current = ReadTreeIfPresent(address);
            if (current?.ContentEquals(expected) == true)
            {
                detail = "Rollback verified; the original tree was already intact.";
                return true;
            }

            _backend.RestoreTree(address, expected);
            bool valid = expected.ContentEquals(ReadExistingTree(address));
            detail = valid
                ? "Rollback verified."
                : "Rollback completed but verification failed.";
            return valid;
        }
        catch (SimulatedProcessTerminationException)
        {
            throw;
        }
        catch (Exception error)
        {
            detail = "Rollback failed: " + error.Message;
            return false;
        }
    }

    private bool TryRestoreRemovedState(
        RegistryKeyRemovalTransaction transaction,
        out string detail)
    {
        try
        {
            RegistryKeyTreeSnapshot? current = ReadTreeIfPresent(transaction.Address);
            if (current is null)
            {
                detail = "Undo rollback verified; the key is absent.";
                return true;
            }

            if (!current.ContentEquals(transaction.Before))
            {
                detail = "Undo rollback refused because the restored tree changed.";
                return false;
            }

            _backend.DeleteTree(transaction.Address);
            bool valid = IsTreeMissing(transaction.Address);
            detail = valid
                ? "Undo rollback verified."
                : "Undo rollback completed but verification failed.";
            return valid;
        }
        catch (SimulatedProcessTerminationException)
        {
            throw;
        }
        catch (Exception error)
        {
            detail = "Undo rollback failed: " + error.Message;
            return false;
        }
    }

    private bool TryRecoverOriginal(
        RegistryAddress address,
        RegistryKeyTreeSnapshot expected,
        out string detail)
    {
        try
        {
            RegistryKeyTreeSnapshot? current = ReadTreeIfPresent(address);
            if (current is not null)
            {
                if (current.ContentEquals(expected))
                {
                    detail = "Recovery verified; the original tree is intact.";
                    return true;
                }

                detail = "Recovery refused because the registry tree contains newer data.";
                return false;
            }

            _backend.RestoreTree(address, expected);
            bool valid = expected.ContentEquals(ReadExistingTree(address));
            detail = valid
                ? "Recovery restored and verified the original tree."
                : "Recovery restoration did not match the backup.";
            return valid;
        }
        catch (Exception error)
        {
            detail = "Recovery failed: " + error.Message;
            return false;
        }
    }

    private RegistryKeyTreeSnapshot? ReadTreeIfPresent(RegistryAddress address)
    {
        RegistryKeyReadResult read = _backend.ReadKey(address);
        if (!read.Success || read.Snapshot is null)
            throw ReadFailure("Registry key read failed", read.ErrorCode, read.ErrorMessage);
        return read.Snapshot.KeyExists ? ReadExistingTree(address) : null;
    }

    private async Task EnsureNoBlockingTransactionAsync(
        RegistryAddress address,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<RegistryKeyRemovalTransaction> blocking =
            await _journal.GetBlockingAsync(cancellationToken).ConfigureAwait(false);
        if (blocking.Any(transaction => PathsOverlap(transaction.Address, address)))
            throw new RegistryRepairException(
                "A previous removal transaction for this registry tree is unresolved.");
    }

    private static bool PathsOverlap(RegistryAddress left, RegistryAddress right)
    {
        RegistryAddress normalizedLeft = NormalizeKeyAddress(left);
        RegistryAddress normalizedRight = NormalizeKeyAddress(right);
        if (normalizedLeft.Hive != normalizedRight.Hive || normalizedLeft.View != normalizedRight.View)
            return false;

        return string.Equals(
                   normalizedLeft.KeyPath,
                   normalizedRight.KeyPath,
                   StringComparison.OrdinalIgnoreCase) ||
               normalizedLeft.KeyPath.StartsWith(
                   normalizedRight.KeyPath + "\\",
                   StringComparison.OrdinalIgnoreCase) ||
               normalizedRight.KeyPath.StartsWith(
                   normalizedLeft.KeyPath + "\\",
                   StringComparison.OrdinalIgnoreCase);
    }

    private static RegistryAddress NormalizeKeyAddress(RegistryAddress address) =>
        address.Normalize() with { ValueName = string.Empty };

    private static RegistryRepairException ReadFailure(
        string prefix,
        string? code,
        string? message) =>
        new($"{prefix}: {code ?? message ?? "unknown error"}.");
}
