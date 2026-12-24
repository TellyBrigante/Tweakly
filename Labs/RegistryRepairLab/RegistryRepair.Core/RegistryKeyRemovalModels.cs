using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace RegistryRepair.Core;

public sealed record RegistryKeyTreeSnapshot(
    RegistryKeySnapshot Key,
    IReadOnlyDictionary<string, RegistryKeyTreeSnapshot> SubKeys)
{
    public RegistryKeyTreeSnapshot DeepCopy() => new(
        Key.DeepCopy(),
        SubKeys.ToDictionary(
            item => item.Key,
            item => item.Value.DeepCopy(),
            StringComparer.OrdinalIgnoreCase));

    public bool ContentEquals(RegistryKeyTreeSnapshot? other)
    {
        if (other is null || !Key.ContentEquals(other.Key) || SubKeys.Count != other.SubKeys.Count)
            return false;

        foreach ((string name, RegistryKeyTreeSnapshot tree) in SubKeys)
        {
            RegistryKeyTreeSnapshot? match = other.SubKeys
                .Where(item => string.Equals(item.Key, name, StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Value)
                .FirstOrDefault();
            if (match is null || !tree.ContentEquals(match))
                return false;
        }

        return true;
    }

    public string Fingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendTree(hash, this);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendTree(IncrementalHash hash, RegistryKeyTreeSnapshot tree)
    {
        hash.AppendData([(byte)(tree.Key.KeyExists ? 1 : 0)]);
        AppendString(hash, tree.Key.SecurityDescriptorSddl ?? string.Empty);

        AppendInt32(hash, tree.Key.Values.Count);
        foreach ((string name, RawRegistryValue value) in tree.Key.Values
                     .OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            AppendString(hash, name.ToUpperInvariant());
            AppendUInt32(hash, (uint)value.Type);
            AppendBytes(hash, value.Data);
        }

        AppendInt32(hash, tree.SubKeys.Count);
        foreach ((string name, RegistryKeyTreeSnapshot child) in tree.SubKeys
                     .OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            AppendString(hash, name.ToUpperInvariant());
            AppendTree(hash, child);
        }
    }

    private static void AppendString(IncrementalHash hash, string value) =>
        AppendBytes(hash, Encoding.UTF8.GetBytes(value));

    private static void AppendBytes(IncrementalHash hash, byte[] value)
    {
        AppendInt32(hash, value.Length);
        hash.AppendData(value);
    }

    private static void AppendInt32(IncrementalHash hash, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        hash.AppendData(bytes);
    }

    private static void AppendUInt32(IncrementalHash hash, uint value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        hash.AppendData(bytes);
    }
}

public sealed record RegistryKeyRemovalCandidate(
    string RuleId,
    RegistryAddress Address,
    string ObservedTreeFingerprint,
    string Source,
    string Reason);

public enum RegistryKeyRemovalState
{
    Prepared,
    Committed,
    RolledBack,
    RollbackFailed,
    UndoPrepared,
    Undone,
    UndoFailed,
    Recovered,
}

public sealed record RegistryKeyRemovalTransaction(
    Guid Id,
    string RuleId,
    RegistryAddress Address,
    RegistryKeyTreeSnapshot Before,
    RegistryKeyRemovalState State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Source,
    string Reason,
    string? Detail)
{
    public RegistryKeyRemovalTransaction WithState(
        RegistryKeyRemovalState state,
        string? detail = null) =>
        this with
        {
            State = state,
            UpdatedAt = DateTimeOffset.UtcNow,
            Detail = detail,
        };

    public RegistryKeyRemovalTransaction DeepCopy() =>
        this with { Before = Before.DeepCopy() };
}

public sealed record RegistryKeyRemovalResult(
    bool Success,
    bool RollbackSucceeded,
    RegistryKeyRemovalTransaction Transaction,
    string Message);

public sealed record RegistryKeyRemovalUndoResult(
    bool Success,
    RegistryKeyRemovalTransaction Transaction,
    string Message);

public interface IRegistryKeyTreeBackend : IRegistryInspectionBackend
{
    void DeleteTree(RegistryAddress address);

    void RestoreTree(RegistryAddress address, RegistryKeyTreeSnapshot snapshot);
}

public interface IRegistryKeyRemovalJournal
{
    Task SaveAsync(RegistryKeyRemovalTransaction transaction, CancellationToken cancellationToken);

    Task<RegistryKeyRemovalTransaction?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<RegistryKeyRemovalTransaction>> GetIncompleteAsync(
        CancellationToken cancellationToken);

    Task<IReadOnlyList<RegistryKeyRemovalTransaction>> GetBlockingAsync(
        CancellationToken cancellationToken);
}

public interface IRegistryKeyRemovalFaultInjector
{
    void AfterKeyDeletion(RegistryKeyRemovalTransaction transaction);
}

public sealed class NoRegistryKeyRemovalFaults : IRegistryKeyRemovalFaultInjector
{
    public static NoRegistryKeyRemovalFaults Instance { get; } = new();

    private NoRegistryKeyRemovalFaults()
    {
    }

    public void AfterKeyDeletion(RegistryKeyRemovalTransaction transaction)
    {
    }
}
