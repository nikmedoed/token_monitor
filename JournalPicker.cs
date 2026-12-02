using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using static TokenMonitor.MonitorVisuals;
using static TokenMonitor.UiText;

namespace TokenMonitor;

sealed class JournalPicker(string sessions, LogReader reader)
{
    private readonly ResourceDictionary menuTheme = new()
    {
        Source = new Uri("pack://application:,,,/JournalMenu.xaml")
    };
    private ContextMenu? journalMenu;

    public bool IsOpen => journalMenu?.IsOpen == true;

    public async Task Open(Button anchor, Window owner, bool demo, string? selectedJournal,
        Func<string?, Task> selectJournal, Action onClosed)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MaxHeight = 340, MaxWidth = 390,
            Style = (Style)menuTheme["JournalMenu"]
        };
        menu.Resources.MergedDictionaries.Add(menuTheme);
        journalMenu = menu;
        menu.Closed += (_, _) =>
        {
            journalMenu = null;
            Application.Current.Dispatcher.BeginInvoke(onClosed);
        };

        var follow = new MenuItem
        {
            Header = T("FollowLatest"),
            IsCheckable = true,
            IsChecked = !demo && selectedJournal is null
        };
        follow.Click += async (_, _) => await selectJournal(null);
        menu.Items.Add(follow);
        menu.Items.Add(new Separator());
        var loading = new MenuItem { Header = T("LoadingJournals"), IsEnabled = false };
        menu.Items.Add(loading);
        menu.IsOpen = true;

        JournalEntry[] entries;
        try { entries = await Task.Run(reader.RecentJournals); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            loading.Header = T("JournalListFailed");
            return;
        }

        if (!menu.IsOpen) return;
        menu.Items.Remove(loading);
        if (entries.Length == 0)
            menu.Items.Add(new MenuItem { Header = T("NoJournals"), IsEnabled = false });

        foreach (var entry in entries)
        {
            string id = JournalEntry.ShortId(entry.Path);
            string folder = entry.Project.Length == 0 ? T("Session") : entry.Project;
            var entryText = new StackPanel { MaxWidth = 355 };
            entryText.Children.Add(Label($"{folder} · {id}", 12, ForegroundColor, bold: true));
            string metadata = T("JournalMetadata", entry.Updated, Math.Ceiling(entry.Bytes / 1024d));
            if (entry.Model.Length > 0) metadata += " · " + entry.Model;
            entryText.Children.Add(Label(metadata, 11, MutedColor));
            var item = new MenuItem
            {
                Header = entryText, ToolTip = entry.Path, IsCheckable = true,
                IsChecked = !demo && string.Equals(selectedJournal, entry.Path, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += async (_, _) => await selectJournal(entry.Path);
            menu.Items.Add(item);
        }
        if (entries.Length < 30) return;

        menu.Items.Add(new Separator());
        var browse = new MenuItem { Header = T("OlderJournal") };
        browse.Click += async (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = T("BrowseJournal"), InitialDirectory = sessions,
                Filter = T("JournalFilter")
            };
            if (dialog.ShowDialog(owner) != true) return;
            string relative = Path.GetRelativePath(sessions, dialog.FileName);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                !dialog.SafeFileName.StartsWith("rollout-", StringComparison.OrdinalIgnoreCase) ||
                !dialog.SafeFileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(owner, T("InvalidJournal"), "Codex Live Monitor");
                return;
            }
            await selectJournal(dialog.FileName);
        };
        menu.Items.Add(browse);
    }
}
