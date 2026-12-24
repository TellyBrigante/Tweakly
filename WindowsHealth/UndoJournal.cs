using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Optimisation_Tool.Helpers;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>État d'avant d'un réglage modifié par le bilan, suffisant pour le remettre tel quel.</summary>
    internal sealed record UndoEntry(string Kind, string Target, string Label, string? Previous, DateTime When);

    /// <summary>
    /// Journal des changements réversibles (<c>config\tweakly-windows-health.json</c>).
    /// L'écriture passe par un fichier temporaire : une coupure ne peut pas laisser un journal tronqué.
    /// </summary>
    internal sealed class UndoJournal
    {
        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
        private readonly string _path;
        private readonly object _lock = new();

        public UndoJournal(string? path = null) => _path = path ?? PathLayout.WindowsHealthFile;

        public IReadOnlyList<UndoEntry> Read()
        {
            lock (_lock) return Load();
        }

        /// <summary>Le premier état connu est conservé : c'est celui d'avant toute intervention de Tweakly.</summary>
        public void Add(UndoEntry entry)
        {
            lock (_lock)
            {
                List<UndoEntry> entries = Load();
                if (entries.Any(existing => Same(existing, entry))) return;
                entries.Add(entry);
                Save(entries);
            }
        }

        public void Remove(UndoEntry entry)
        {
            lock (_lock)
            {
                List<UndoEntry> entries = Load();
                if (entries.RemoveAll(existing => Same(existing, entry)) > 0) Save(entries);
            }
        }

        private static bool Same(UndoEntry left, UndoEntry right)
            => left.Kind == right.Kind && left.Target.Equals(right.Target, StringComparison.OrdinalIgnoreCase);

        private List<UndoEntry> Load()
        {
            if (!File.Exists(_path)) return new List<UndoEntry>();
            try
            {
                return JsonSerializer.Deserialize<List<UndoEntry>>(File.ReadAllText(_path)) ?? new List<UndoEntry>();
            }
            catch (JsonException ex)
            {
                // Journal illisible : on le met de côté au lieu de l'écraser.
                AppLog.Error("État de Windows : journal d'annulation illisible", ex);
                File.Move(_path, _path + ".illisible", overwrite: true);
                return new List<UndoEntry>();
            }
        }

        private void Save(List<UndoEntry> entries)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries, Options));
            File.Move(temporary, _path, overwrite: true);
        }
    }
}
