using RegistryRepair.Core;

namespace RegistryRepair.Tests;

internal static class RegistryKeyRemovalTests
{
    private const string RootPath = @"SOFTWARE\Tweakly\RemovalTest";

    public static IEnumerable<(string Name, Func<Task> Run)> All()
    {
        yield return ("key removal: recursive backup precedes deletion", RecursiveBackupPrecedesDeletion);
        yield return ("key removal: journal failure prevents deletion", JournalFailurePreventsDeletion);
        yield return ("key removal: stale scan prevents deletion", StaleScanPreventsDeletion);
        yield return ("key removal: failed deletion restores complete tree", FailedDeletionRestoresCompleteTree);
        yield return ("key removal: failed verification restores complete tree", FailedVerificationRestoresCompleteTree);
        yield return ("key removal: undo restores complete tree", UndoRestoresCompleteTree);
        yield return ("key removal: undo preserves recreated key", UndoPreservesRecreatedKey);
        yield return ("key removal: interrupted deletion is recovered", InterruptedDeletionIsRecovered);
        yield return ("key removal: recovery preserves divergent tree", RecoveryPreservesDivergentTree);
        yield return ("key removal: unreadable descendant prevents deletion", UnreadableDescendantPreventsDeletion);
    }

    private static async Task RecursiveBackupPrecedesDeletion()
    {
        Fixture fixture = CreateFixture();
        RegistryKeyRemovalResult result = await fixture.Engine.RemoveAsync(fixture.Candidate);

        True(result.Success);
        Equal(RegistryKeyRemovalState.Committed, result.Transaction.State);
        True(fixture.Backend.GetTree(Address()) is null);
        True(result.Transaction.Before.ContentEquals(fixture.Original));
        True(fixture.Events.IndexOf("journal:Prepared") < fixture.Events.IndexOf("backend:delete"));
    }

    private static async Task JournalFailurePreventsDeletion()
    {
        Fixture fixture = CreateFixture();
        fixture.Journal.FailNextSave = true;

        await Throws<IOException>(() => fixture.Engine.RemoveAsync(fixture.Candidate));
        Equal(0, fixture.Backend.DeleteCalls);
        True(fixture.Original.ContentEquals(fixture.Backend.GetTree(Address())));
    }

    private static async Task StaleScanPreventsDeletion()
    {
        Fixture fixture = CreateFixture();
        RegistryKeyTreeSnapshot changed = Tree("changed");
        fixture.Backend.Seed(Address(), changed);

        await Throws<RegistryRepairException>(() => fixture.Engine.RemoveAsync(fixture.Candidate));
        Equal(0, fixture.Backend.DeleteCalls);
        True(changed.ContentEquals(fixture.Backend.GetTree(Address())));
    }

    private static async Task FailedDeletionRestoresCompleteTree()
    {
        Fixture fixture = CreateFixture();
        fixture.Backend.FailDeleteAfterMutation = true;

        RegistryKeyRemovalResult result = await fixture.Engine.RemoveAsync(fixture.Candidate);

        False(result.Success);
        True(result.RollbackSucceeded);
        Equal(RegistryKeyRemovalState.RolledBack, result.Transaction.State);
        True(fixture.Original.ContentEquals(fixture.Backend.GetTree(Address())));
    }

    private static async Task FailedVerificationRestoresCompleteTree()
    {
        Fixture fixture = CreateFixture();
        fixture.Backend.LeaveTreeAfterDelete = true;

        RegistryKeyRemovalResult result = await fixture.Engine.RemoveAsync(fixture.Candidate);

        False(result.Success);
        True(result.RollbackSucceeded);
        Equal(RegistryKeyRemovalState.RolledBack, result.Transaction.State);
        True(fixture.Original.ContentEquals(fixture.Backend.GetTree(Address())));
    }

    private static async Task UndoRestoresCompleteTree()
    {
        Fixture fixture = CreateFixture();
        RegistryKeyRemovalResult removal = await fixture.Engine.RemoveAsync(fixture.Candidate);

        RegistryKeyRemovalUndoResult undo = await fixture.Engine.UndoAsync(removal.Transaction.Id);

        True(undo.Success);
        Equal(RegistryKeyRemovalState.Undone, undo.Transaction.State);
        True(fixture.Original.ContentEquals(fixture.Backend.GetTree(Address())));
    }

    private static async Task UndoPreservesRecreatedKey()
    {
        Fixture fixture = CreateFixture();
        RegistryKeyRemovalResult removal = await fixture.Engine.RemoveAsync(fixture.Candidate);
        RegistryKeyTreeSnapshot recreated = Tree("new owner");
        fixture.Backend.Seed(Address(), recreated);

        await Throws<RegistryRepairException>(() => fixture.Engine.UndoAsync(removal.Transaction.Id));

        True(recreated.ContentEquals(fixture.Backend.GetTree(Address())));
        Equal(0, fixture.Backend.RestoreCalls);
    }

    private static async Task InterruptedDeletionIsRecovered()
    {
        Fixture fixture = CreateFixture(new TerminateAfterDeletion());

        await Throws<SimulatedProcessTerminationException>(
            () => fixture.Engine.RemoveAsync(fixture.Candidate));
        True(fixture.Backend.GetTree(Address()) is null);
        Equal(1, (await fixture.Journal.GetIncompleteAsync(CancellationToken.None)).Count);

        var recoveryEngine = new RegistryKeyRemovalEngine(fixture.Backend, fixture.Journal);
        RegistryKeyRemovalTransaction recovered =
            (await recoveryEngine.RecoverIncompleteAsync()).Single();

        Equal(RegistryKeyRemovalState.Recovered, recovered.State);
        True(fixture.Original.ContentEquals(fixture.Backend.GetTree(Address())));
    }

    private static async Task RecoveryPreservesDivergentTree()
    {
        Fixture fixture = CreateFixture(new TerminateAfterDeletion());
        await Throws<SimulatedProcessTerminationException>(
            () => fixture.Engine.RemoveAsync(fixture.Candidate));
        RegistryKeyTreeSnapshot newer = Tree("new owner");
        fixture.Backend.Seed(Address(), newer);

        var recoveryEngine = new RegistryKeyRemovalEngine(fixture.Backend, fixture.Journal);
        RegistryKeyRemovalTransaction recovered =
            (await recoveryEngine.RecoverIncompleteAsync()).Single();

        Equal(RegistryKeyRemovalState.RollbackFailed, recovered.State);
        True(newer.ContentEquals(fixture.Backend.GetTree(Address())));
    }

    private static async Task UnreadableDescendantPreventsDeletion()
    {
        Fixture fixture = CreateFixture();
        fixture.Backend.DeniedPaths.Add(RootPath + @"\Settings");

        await Throws<RegistryRepairException>(() => fixture.Engine.RemoveAsync(fixture.Candidate));

        Equal(0, fixture.Backend.DeleteCalls);
        fixture.Backend.DeniedPaths.Clear();
        True(fixture.Original.ContentEquals(fixture.Backend.GetTree(Address())));
    }

    private static Fixture CreateFixture(IRegistryKeyRemovalFaultInjector? faults = null)
    {
        var events = new List<string>();
        var backend = new InMemoryKeyTreeBackend(events);
        RegistryKeyTreeSnapshot original = Tree("original");
        backend.Seed(Address(), original);
        var journal = new InMemoryKeyRemovalJournal(events);
        var engine = new RegistryKeyRemovalEngine(backend, journal, faults);
        RegistryKeyRemovalCandidate candidate = engine.CaptureCandidate(
            "LAB-REMOVE-001",
            Address(),
            "Tweakly registry laboratory",
            "Verified orphan test key.");
        return new Fixture(events, backend, journal, engine, candidate, original);
    }

    private static RegistryAddress Address() => new(
        RegistryHiveId.CurrentUser,
        RegistryViewId.Registry64,
        RootPath,
        string.Empty);

    private static RegistryKeyTreeSnapshot Tree(string marker) => new(
        Key(("DisplayName", RawRegistryValue.String(marker))),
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

    private static void True(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Expected true.");
    }

    private static void False(bool condition) => True(!condition);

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

    private sealed record Fixture(
        List<string> Events,
        InMemoryKeyTreeBackend Backend,
        InMemoryKeyRemovalJournal Journal,
        RegistryKeyRemovalEngine Engine,
        RegistryKeyRemovalCandidate Candidate,
        RegistryKeyTreeSnapshot Original);

    private sealed class TerminateAfterDeletion : IRegistryKeyRemovalFaultInjector
    {
        public void AfterKeyDeletion(RegistryKeyRemovalTransaction transaction) =>
            throw new SimulatedProcessTerminationException();
    }

    private sealed class InMemoryKeyRemovalJournal : IRegistryKeyRemovalJournal
    {
        private readonly List<string> _events;
        private readonly Dictionary<Guid, RegistryKeyRemovalTransaction> _transactions = [];

        public InMemoryKeyRemovalJournal(List<string> events) => _events = events;

        public bool FailNextSave { get; set; }

        public Task SaveAsync(
            RegistryKeyRemovalTransaction transaction,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailNextSave)
            {
                FailNextSave = false;
                throw new IOException("Simulated journal failure.");
            }

            _events.Add("journal:" + transaction.State);
            _transactions[transaction.Id] = transaction.DeepCopy();
            return Task.CompletedTask;
        }

        public Task<RegistryKeyRemovalTransaction?> GetAsync(
            Guid id,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                _transactions.TryGetValue(id, out RegistryKeyRemovalTransaction? transaction)
                    ? transaction.DeepCopy()
                    : null);
        }

        public Task<IReadOnlyList<RegistryKeyRemovalTransaction>> GetIncompleteAsync(
            CancellationToken cancellationToken) =>
            SelectAsync(
                transaction => transaction.State is RegistryKeyRemovalState.Prepared or
                    RegistryKeyRemovalState.UndoPrepared,
                cancellationToken);

        public Task<IReadOnlyList<RegistryKeyRemovalTransaction>> GetBlockingAsync(
            CancellationToken cancellationToken) =>
            SelectAsync(
                transaction => transaction.State is RegistryKeyRemovalState.Prepared or
                    RegistryKeyRemovalState.RollbackFailed or
                    RegistryKeyRemovalState.UndoPrepared or
                    RegistryKeyRemovalState.UndoFailed,
                cancellationToken);

        private Task<IReadOnlyList<RegistryKeyRemovalTransaction>> SelectAsync(
            Func<RegistryKeyRemovalTransaction, bool> predicate,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<RegistryKeyRemovalTransaction> result = _transactions.Values
                .Where(predicate)
                .Select(transaction => transaction.DeepCopy())
                .ToArray();
            return Task.FromResult(result);
        }
    }

    private sealed class InMemoryKeyTreeBackend : IRegistryKeyTreeBackend
    {
        private readonly List<string> _events;
        private readonly Dictionary<string, Node> _nodes = new(StringComparer.OrdinalIgnoreCase);

        public InMemoryKeyTreeBackend(List<string> events) => _events = events;

        public HashSet<string> DeniedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool FailDeleteAfterMutation { get; set; }
        public bool LeaveTreeAfterDelete { get; set; }
        public int DeleteCalls { get; private set; }
        public int RestoreCalls { get; private set; }

        public RegistryKeyReadResult ReadKey(RegistryAddress address)
        {
            RegistryAddress normalized = Normalize(address);
            if (DeniedPaths.Contains(normalized.KeyPath))
                return RegistryKeyReadResult.Failure("ACCESS_DENIED", "Simulated access refusal.");
            return _nodes.TryGetValue(Token(normalized), out Node? node)
                ? RegistryKeyReadResult.FromSnapshot(node.Snapshot)
                : RegistryKeyReadResult.FromSnapshot(MissingKey());
        }

        public RegistrySubKeyReadResult EnumerateSubKeyNames(RegistryAddress address)
        {
            RegistryAddress normalized = Normalize(address);
            if (DeniedPaths.Contains(normalized.KeyPath))
                return RegistrySubKeyReadResult.Failure("ACCESS_DENIED", "Simulated access refusal.");
            if (!_nodes.ContainsKey(Token(normalized)))
                return RegistrySubKeyReadResult.FromNames(false, []);

            string prefix = normalized.KeyPath + "\\";
            string[] children = _nodes.Values
                .Where(node => SameContext(node.Address, normalized) &&
                    node.Address.KeyPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(node => node.Address.KeyPath[prefix.Length..].Split('\\')[0])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return RegistrySubKeyReadResult.FromNames(true, children);
        }

        public void DeleteTree(RegistryAddress address)
        {
            DeleteCalls++;
            _events.Add("backend:delete");
            if (!LeaveTreeAfterDelete)
                RemoveNodes(address);
            if (FailDeleteAfterMutation)
            {
                FailDeleteAfterMutation = false;
                throw new IOException("Simulated deletion failure.");
            }
        }

        public void RestoreTree(RegistryAddress address, RegistryKeyTreeSnapshot snapshot)
        {
            RestoreCalls++;
            RemoveNodes(address);
            SeedNodes(Normalize(address), snapshot);
        }

        public void Seed(RegistryAddress address, RegistryKeyTreeSnapshot snapshot)
        {
            RemoveNodes(address);
            SeedNodes(Normalize(address), snapshot);
        }

        public RegistryKeyTreeSnapshot? GetTree(RegistryAddress address)
        {
            RegistryAddress normalized = Normalize(address);
            if (!_nodes.TryGetValue(Token(normalized), out Node? node))
                return null;

            var children = new Dictionary<string, RegistryKeyTreeSnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in EnumerateSubKeyNames(normalized).SubKeyNames)
                children[name] = GetTree(normalized with
                {
                    KeyPath = normalized.KeyPath + "\\" + name,
                })!;
            return new RegistryKeyTreeSnapshot(node.Snapshot.DeepCopy(), children);
        }

        private void SeedNodes(RegistryAddress address, RegistryKeyTreeSnapshot tree)
        {
            _nodes[Token(address)] = new Node(address, tree.Key.DeepCopy());
            foreach ((string name, RegistryKeyTreeSnapshot child) in tree.SubKeys)
                SeedNodes(address with { KeyPath = address.KeyPath + "\\" + name }, child);
        }

        private void RemoveNodes(RegistryAddress address)
        {
            RegistryAddress normalized = Normalize(address);
            string prefix = normalized.KeyPath + "\\";
            string[] matching = _nodes
                .Where(item => SameContext(item.Value.Address, normalized) &&
                    (string.Equals(
                         item.Value.Address.KeyPath,
                         normalized.KeyPath,
                         StringComparison.OrdinalIgnoreCase) ||
                     item.Value.Address.KeyPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                .Select(item => item.Key)
                .ToArray();
            foreach (string key in matching)
                _nodes.Remove(key);
        }

        private static RegistryAddress Normalize(RegistryAddress address) =>
            address.Normalize() with { ValueName = string.Empty };

        private static string Token(RegistryAddress address) =>
            $"{address.Hive}|{address.View}|{address.KeyPath}";

        private static bool SameContext(RegistryAddress left, RegistryAddress right) =>
            left.Hive == right.Hive && left.View == right.View;

        private static RegistryKeySnapshot MissingKey() => new(
            false,
            new Dictionary<string, RawRegistryValue>(StringComparer.OrdinalIgnoreCase),
            null);

        private sealed record Node(RegistryAddress Address, RegistryKeySnapshot Snapshot);
    }
}
