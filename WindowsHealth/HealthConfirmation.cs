using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Dernière étape avant d'agir : liste exactement ce qui va être fait, par type d'action.</summary>
    internal static class HealthConfirmation
    {
        public static bool Ask(IReadOnlyList<HealthFinding> selection)
            => MessageBox.Show(Describe(selection), "Corriger Windows", MessageBoxButton.OKCancel,
                MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

        internal static string Describe(IReadOnlyList<HealthFinding> selection)
        {
            string Part(string title, FixKind kind)
            {
                string[] lines = selection.Where(item => item.Fix?.Kind == kind).Select(item =>
                    "   •  " + item.Fix!.Target + (item.ReclaimableBytes > 0 ? $" ({item.Measure})" : "")).ToArray();
                return lines.Length == 0 ? "" : title + "\n" + string.Join("\n", lines);
            }
            return string.Join("\n\n", new[]
            {
                Part("Créer d'abord, pour pouvoir revenir en arrière :", FixKind.Protect),
                Part("Ne plus lancer avec Windows (réactivable à tout moment) :", FixKind.Startup),
                Part("Supprimer définitivement :", FixKind.Delete),
            }.Where(part => part.Length > 0));
        }
    }
}
