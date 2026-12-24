using System.Security.Cryptography;
using RegistryRepair.Core;

namespace RegistryRepair.Tests;

internal static class RegistryKeyRemovalJournalTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> All()
    {
        yield return ("key removal journal: recursive tree and states persist", RecursiveTreeAndStatesPersist);
        yield return ("key removal journal: committed history survives reopening", CommittedHistorySurvivesReopening);
        yield return ("key removal journal: restored removal leaves history", RestoredRemovalLeavesHistory);
        yield return ("key removal journal: history respects cancellation", HistoryRespectsCancellation);
        yield return ("key removal journal: altered file is rejected", AlteredFileIsRejected);
        yield return ("key removal journal: truncated file is rejected", TruncatedFileIsRejected);
        yield return ("key removal journal: another key is rejected", AnotherKeyIsRejected);
        yield return ("key removal journal: file identifier mismatch is rejected", FileIdentifierMismatchIsRejected);
    }

    private static async Task RecursiveTreeAndStatesPersist()
    {
        string directory = TemporaryDirectory();
        byte[] key = AuthenticationKey();
        RegistryKeyRemovalTransaction prepared = Transaction();
        try
        {
            using (var journal = new FileRegistryKeyRemovalJournal(directory, key))
                await journal.SaveAsync(prepared, CancellationToken.None);

            using var reopened = new FileRegistryKeyRemovalJournal(directory, key);
            RegistryKeyRemovalTransaction loaded =
                await reopened.GetAsync(prepared.Id, CancellationToken.None)
                ?? throw new InvalidOperationException("Expected persisted transaction.");

            True(prepared.Before.ContentEquals(loaded.Before));
            Equal(prepared.State, loaded.State);
            Equal(1, (await reopened.GetIncompleteAsync(CancellationToken.None)).Count);

            await reopened.SaveAsync(loaded.WithState(RegistryKeyRemovalState.Committed), CancellationToken.None);
            Equal(0, (await reopened.GetIncompleteAsync(CancellationToken.None)).Count);

            RegistryKeyRemovalTransaction undoPrepared = loaded.WithState(RegistryKeyRemovalState.UndoPrepared);
            await reopened.SaveAsync(undoPrepared, CancellationToken.None);
            Equal(1, (await reopened.GetIncompleteAsync(CancellationToken.None)).Count);

            await reopened.SaveAsync(undoPrepared.WithState(RegistryKeyRemovalState.Undone), CancellationToken.None);
            Equal(0, (await reopened.GetBlockingAsync(CancellationToken.None)).Count);

            await reopened.SaveAsync(loaded.WithState(RegistryKeyRemovalState.RollbackFailed), CancellationToken.None);
            Equal(1, (await reopened.GetBlockingAsync(CancellationToken.None)).Count);
            Equal(0, Directory.EnumerateFiles(directory, "*.tmp").Count());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task CommittedHistorySurvivesReopening()
    {
        await WithSavedTransaction(async (directory, key, transaction) =>
        {
            using (var journal = new FileRegistryKeyRemovalJournal(directory, key))
            {
                await journal.SaveAsync(transaction.WithState(RegistryKeyRemovalState.Committed), CancellationToken.None);
                foreach (RegistryKeyRemovalState state in Enum.GetValues<RegistryKeyRemovalState>()
                             .Where(state => state != RegistryKeyRemovalState.Committed))
                    await journal.SaveAsync(Transaction().WithState(state), CancellationToken.None);
            }

            using var reopened = new FileRegistryKeyRemovalJournal(directory, key);
            IReadOnlyList<RegistryKeyRemovalTransaction> history =
                await reopened.GetCommittedAsync(CancellationToken.None);
            Equal(1, history.Count);
            Equal(transaction.Id, history[0].Id);
            True(transaction.Before.ContentEquals(history[0].Before));
            Equal(0, Directory.EnumerateFiles(directory, "*.tmp").Count());
        });
    }

    private static async Task RestoredRemovalLeavesHistory()
    {
        await WithSavedTransaction(async (directory, key, transaction) =>
        {
            using (var journal = new FileRegistryKeyRemovalJournal(directory, key))
            {
                await journal.SaveAsync(transaction.WithState(RegistryKeyRemovalState.Committed), CancellationToken.None);
                Equal(1, (await journal.GetCommittedAsync(CancellationToken.None)).Count);
                await journal.SaveAsync(transaction.WithState(RegistryKeyRemovalState.Undone), CancellationToken.None);
            }

            using var reopened = new FileRegistryKeyRemovalJournal(directory, key);
            Equal(0, (await reopened.GetCommittedAsync(CancellationToken.None)).Count);
        });
    }

    private static async Task HistoryRespectsCancellation()
    {
        await WithSavedTransaction(async (directory, key, transaction) =>
        {
            using var journal = new FileRegistryKeyRemovalJournal(directory, key);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Throws<OperationCanceledException>(() => journal.GetCommittedAsync(cancellation.Token));
            Equal(transaction.State, (await journal.GetAsync(transaction.Id, CancellationToken.None))!.State);
        });
    }

    private static async Task AlteredFileIsRejected()
    {
        await WithSavedTransaction(async (directory, key, transaction) =>
        {
            string path = PathFor(directory, transaction.Id);
            string json = await File.ReadAllTextAsync(path);
            await File.WriteAllTextAsync(path, json.Replace("Verified orphan", "Altered orphan", StringComparison.Ordinal));

            using var journal = new FileRegistryKeyRemovalJournal(directory, key);
            await Throws<RegistryRepairException>(() => journal.GetAsync(transaction.Id, CancellationToken.None));
            await Throws<RegistryRepairException>(() => journal.GetCommittedAsync(CancellationToken.None));
        });
    }

    private static async Task TruncatedFileIsRejected()
    {
        await WithSavedTransaction(async (directory, key, transaction) =>
        {
            string path = PathFor(directory, transaction.Id);
            byte[] json = await File.ReadAllBytesAsync(path);
            await File.WriteAllBytesAsync(path, json[..(json.Length / 2)]);

            using var journal = new FileRegistryKeyRemovalJournal(directory, key);
            await Throws<RegistryRepairException>(() => journal.GetAsync(transaction.Id, CancellationToken.None));
            await Throws<RegistryRepairException>(() => journal.GetCommittedAsync(CancellationToken.None));
        });
    }

    private static async Task AnotherKeyIsRejected()
    {
        await WithSavedTransaction(async (directory, _, transaction) =>
        {
            byte[] otherKey = AuthenticationKey(97);
            try
            {
                using var journal = new FileRegistryKeyRemovalJournal(directory, otherKey);
                await Throws<RegistryRepairException>(() => journal.GetAsync(transaction.Id, CancellationToken.None));
                await Throws<RegistryRepairException>(() => journal.GetCommittedAsync(CancellationToken.None));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(otherKey);
            }
        });
    }

    private static async Task FileIdentifierMismatchIsRejected()
    {
        await WithSavedTransaction(async (directory, key, transaction) =>
        {
            Guid anotherId = Guid.NewGuid();
            File.Move(PathFor(directory, transaction.Id), PathFor(directory, anotherId));

            using var journal = new FileRegistryKeyRemovalJournal(directory, key);
            await Throws<RegistryRepairException>(() => journal.GetAsync(anotherId, CancellationToken.None));
            await Throws<RegistryRepairException>(() => journal.GetCommittedAsync(CancellationToken.None));
        });
    }

    private static async Task WithSavedTransaction(
        Func<string, byte[], RegistryKeyRemovalTransaction, Task> assertion)
    {
        string directory = TemporaryDirectory();
        byte[] key = AuthenticationKey();
        RegistryKeyRemovalTransaction transaction = Transaction();
        try
        {
            using (var journal = new FileRegistryKeyRemovalJournal(directory, key))
                await journal.SaveAsync(transaction, CancellationToken.None);
            await assertion(directory, key, transaction);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            Directory.Delete(directory, recursive: true);
        }
    }

    private static RegistryKeyRemovalTransaction Transaction()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new RegistryKeyRemovalTransaction(
            Guid.NewGuid(),
            "LAB-REMOVE-JOURNAL-001",
            new RegistryAddress(
                RegistryHiveId.CurrentUser,
                RegistryViewId.Registry64,
                @"SOFTWARE\Tweakly\JournalTest",
                string.Empty),
            Tree(),
            RegistryKeyRemovalState.Prepared,
            now,
            now,
            "Tweakly registry laboratory",
            "Verified orphan test key.",
            null);
    }

    private static RegistryKeyTreeSnapshot Tree() => new(
        Key(("DisplayName", RawRegistryValue.String("Journal test"))),
        new Dictionary<string, RegistryKeyTreeSnapshot>(StringComparer.OrdinalIgnoreCase)
        {
            ["Settings"] = new(
                Key(("Enabled", RawRegistryValue.DWord(1))),
                new Dictionary<string, RegistryKeyTreeSnapshot>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Nested"] = new(
                        Key(("Payload", new RawRegistryValue(RegistryValueType.Binary, [1, 2, 3]))),
                        new Dictionary<string, RegistryKeyTreeSnapshot>(StringComparer.OrdinalIgnoreCase)),
                }),
        });

    private static RegistryKeySnapshot Key(params (string Name, RawRegistryValue Value)[] values) => new(
        true,
        values.ToDictionary(item => item.Name, item => item.Value, StringComparer.OrdinalIgnoreCase),
        "D:AI");

    private static byte[] AuthenticationKey(byte start = 65) =>
        Enumerable.Range(start, 32).Select(value => (byte)value).ToArray();

    private static string TemporaryDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "Tweakly.RegistryKeyJournalTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string PathFor(string directory, Guid id) =>
        Path.Combine(directory, id.ToString("N") + ".json");

    private static void True(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Expected true.");
    }

    private static void Equal<T>(T expected, T actual) where T : notnull
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; actual {actual}.");
    }

    private static async Task Throws<TException>(Func<Task> action) where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
