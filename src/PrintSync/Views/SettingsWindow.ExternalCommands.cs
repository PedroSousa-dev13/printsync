using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PrintSync.Services;
using PrintSync.Services.Destinations;
using PrintSync.Services.Export;
using PrintSync.Services.Integrations;
using PrintSync.Services.Localization;

namespace PrintSync.Views;

public partial class SettingsWindow
{
    private readonly List<ExternalCommandDefinition> _externalCommands = [];
    private bool _loadingCommandForm;

    private void LoadExternalCommandsTab(AppSettings s)
    {
        _externalCommands.Clear();
        _externalCommands.AddRange(ExternalCommandDefinition.NormalizeList(s.ExternalCommands));
        ExternalCmdTimeoutBox.Text = s.ExternalCommandTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AllowShellInterpretersCheck.IsChecked = s.AllowShellInterpreters;
        RefreshExternalCommandsList();
        if (_externalCommands.Count > 0) ExternalCommandsList.SelectedIndex = 0;
        else ClearCommandForm();
        RefreshAutoPostList();
    }

    private void SaveExternalCommandsTab(AppSettings s)
    {
        CommitSelectedCommandForm();
        s.ExternalCommands = ExternalCommandDefinition.NormalizeList(_externalCommands);
        s.ExternalCommandTimeoutSeconds = ClampIntText(ExternalCmdTimeoutBox.Text, s.ExternalCommandTimeoutSeconds, 5, 3600);
        s.AllowShellInterpreters = AllowShellInterpretersCheck.IsChecked == true;

        var validExternalIds = s.ExternalCommands
            .Select(c => ExternalCommandDestinationHandler.DestinationIdFor(c.Id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _autoPostDests.RemoveAll(id => id.StartsWith(ExternalCommandDestinationHandler.Prefix, StringComparison.OrdinalIgnoreCase)
            && !validExternalIds.Contains(id));
    }

    private void AppendExternalCommandComboItems()
    {
        foreach (ExternalCommandDefinition cmd in _externalCommands)
        {
            if (string.IsNullOrWhiteSpace(cmd.ExecutablePath)) continue;
            string id = ExternalCommandDestinationHandler.DestinationIdFor(cmd.Id);
            if (AutoPostAvailableBox.Items.OfType<ComboBoxItem>().Any(i => Equals(i.Tag, id))) continue;
            AutoPostAvailableBox.Items.Add(new ComboBoxItem { Tag = id, Content = cmd.Name });
        }
    }

    private string LabelForAutoPostId(string id) => DestinationCatalog.LabelFor(id,
        new AppSettings { ExternalCommands = _externalCommands });

    private void RefreshExternalCommandsList()
    {
        if (ExternalCommandsList is null) return;
        string? selectedId = (ExternalCommandsList.SelectedItem as ListBoxItem)?.Tag as string;
        ExternalCommandsList.Items.Clear();
        foreach (ExternalCommandDefinition cmd in _externalCommands)
        {
            string label = string.IsNullOrWhiteSpace(cmd.ExecutablePath) ? $"{cmd.Name}  ({cmd.ExecutablePath})" : $"{cmd.Name}  —  {System.IO.Path.GetFileName(cmd.ExecutablePath)}";
            ExternalCommandsList.Items.Add(new ListBoxItem { Tag = cmd.Id, Content = label });
        }
        if (selectedId is not null)
        {
            foreach (ListBoxItem item in ExternalCommandsList.Items)
                if (Equals(item.Tag, selectedId)) { ExternalCommandsList.SelectedItem = item; break; }
        }
    }

    private void ClearCommandForm()
    {
        _loadingCommandForm = true;
        CmdNameBox.Text = "";
        CmdExeBox.Text = "";
        CmdArgsBox.Text = "{0}";
        CmdBackgroundCheck.IsChecked = false;
        CmdReturnEditedCheck.IsChecked = false;
        CmdRedirectCheck.IsChecked = true;
        CmdParseUriCheck.IsChecked = false;
        CmdOutputClipboardCheck.IsChecked = false;
        CmdShowMenuCheck.IsChecked = true;
        _loadingCommandForm = false;
        UpdateCommandTokensPreview();
    }

    private void PopulateCommandForm(ExternalCommandDefinition cmd)
    {
        _loadingCommandForm = true;
        CmdNameBox.Text = cmd.Name;
        CmdExeBox.Text = cmd.ExecutablePath;
        CmdArgsBox.Text = cmd.ArgumentsTemplate;
        CmdBackgroundCheck.IsChecked = cmd.RunInBackground;
        CmdReturnEditedCheck.IsChecked = cmd.ReturnEditedFile;
        CmdRedirectCheck.IsChecked = cmd.RedirectOutput;
        CmdParseUriCheck.IsChecked = cmd.ParseUriFromOutput;
        CmdOutputClipboardCheck.IsChecked = cmd.OutputToClipboard;
        CmdShowMenuCheck.IsChecked = cmd.ShowInMenu;
        _loadingCommandForm = false;
        UpdateCommandTokensPreview();
    }

    private ExternalCommandDefinition ReadCommandForm(string fallbackId) => new()
    {
        Id = fallbackId,
        Name = string.IsNullOrWhiteSpace(CmdNameBox.Text) ? "Command" : CmdNameBox.Text.Trim(),
        ExecutablePath = CmdExeBox.Text.Trim(),
        ArgumentsTemplate = CmdArgsBox.Text ?? "{0}",
        RunInBackground = CmdBackgroundCheck.IsChecked == true,
        ReturnEditedFile = CmdReturnEditedCheck.IsChecked == true,
        RedirectOutput = CmdRedirectCheck.IsChecked == true,
        ParseUriFromOutput = CmdParseUriCheck.IsChecked == true,
        OutputToClipboard = CmdOutputClipboardCheck.IsChecked == true,
        ShowInMenu = CmdShowMenuCheck.IsChecked == true
    };

    private void CommitSelectedCommandForm()
    {
        if (_loadingCommandForm || ExternalCommandsList is null) return;
        string? selectedId = (ExternalCommandsList.SelectedItem as ListBoxItem)?.Tag as string;
        if (selectedId is null) return;
        int index = _externalCommands.FindIndex(c => c.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        ExternalCommandDefinition updated = ReadCommandForm(selectedId);
        if (string.IsNullOrWhiteSpace(updated.ExecutablePath)) return; // Keep previous entry until user provides a path or removes it.
        _externalCommands[index] = updated;
    }

    private void ExternalCommandsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingCommandForm) return;
        ExternalCommandDefinition? selected = (ExternalCommandsList.SelectedItem as ListBoxItem)?.Tag as string is { } id
            ? _externalCommands.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            : null;
        if (selected is not null) PopulateCommandForm(selected);
    }

    private void UpdateCommandTokensPreview()
    {
        if (CmdTokensPreview is null) return;
        var sampleTokens = CommandLineTokenizer.BuildArguments(CmdArgsBox.Text, @"C:\Temp\example.png");
        string exe = string.IsNullOrWhiteSpace(CmdExeBox.Text) ? "app.exe" : CmdExeBox.Text.Trim();
        CmdTokensPreview.Text = Localizer.Instance.Get("Settings_CmdTokensLabel") + ": " + exe + " " +
            string.Join(" ", sampleTokens.Select(t => t.Contains(' ') ? "\"" + t + "\"" : t));
    }

    private void CmdForm_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loadingCommandForm) UpdateCommandTokensPreview();
    }

    private void CmdBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Executável (*.exe)|*.exe|All files|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) CmdExeBox.Text = dialog.FileName;
    }

    private void CmdAdd_Click(object sender, RoutedEventArgs e)
    {
        var candidate = ReadCommandForm(Guid.NewGuid().ToString("N"));
        if (_externalCommands.Count >= 100) return;
        _externalCommands.Add(candidate);
        RefreshExternalCommandsList();
        ExternalCommandsList.SelectedIndex = _externalCommands.Count - 1;
        AppendExternalCommandComboItems();
    }

    private void CmdApply_Click(object sender, RoutedEventArgs e)
    {
        CommitSelectedCommandForm();
        RefreshExternalCommandsList();
        AppendExternalCommandComboItems();
    }

    private void CmdDuplicate_Click(object sender, RoutedEventArgs e)
    {
        if (ExternalCommandsList.SelectedIndex < 0 || _externalCommands.Count >= 100) return;
        ExternalCommandDefinition copy = ReadCommandForm(Guid.NewGuid().ToString("N"));
        copy.Name = (copy.Name + " (copy)");
        _externalCommands.Insert(ExternalCommandsList.SelectedIndex + 1, copy);
        RefreshExternalCommandsList();
        ExternalCommandsList.SelectedIndex = Math.Min(_externalCommands.Count - 1, _externalCommands.FindIndex(c => c.Id == copy.Id));
        AppendExternalCommandComboItems();
    }

    private void CmdRemove_Click(object sender, RoutedEventArgs e)
    {
        int index = ExternalCommandsList.SelectedIndex;
        if (index < 0 || index >= _externalCommands.Count) return;
        string removedId = _externalCommands[index].Id;
        _externalCommands.RemoveAt(index);
        string removedDestId = ExternalCommandDestinationHandler.DestinationIdFor(removedId);
        _autoPostDests.RemoveAll(id => id.Equals(removedDestId, StringComparison.OrdinalIgnoreCase));
        RefreshExternalCommandsList();
        if (_externalCommands.Count > 0)
            ExternalCommandsList.SelectedIndex = Math.Min(index, _externalCommands.Count - 1);
        else ClearCommandForm();
        RefreshM12LocalizedLabels();
    }

    private void CmdPresets_Click(object sender, RoutedEventArgs e)
    {
        var available = ExternalCommandDefinition.GetAvailableBuiltInPresets();
        if (available.Count == 0)
        {
            MessageBox.Show(this, Localizer.Instance.Get("Settings_CmdNoPresetsFound"), "PrintSync", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        foreach (ExternalCommandDefinition preset in available)
        {
            if (_externalCommands.Any(c => c.Id.Equals(preset.Id, StringComparison.OrdinalIgnoreCase))) continue;
            if (_externalCommands.Count >= 100) break;
            _externalCommands.Add(preset);
        }
        RefreshExternalCommandsList();
        RefreshM12LocalizedLabels();
    }

    private async void CmdTest_Click(object sender, RoutedEventArgs e)
    {
        ExternalCommandDefinition candidate = ReadCommandForm("test-cmd");
        if (string.IsNullOrWhiteSpace(candidate.ExecutablePath))
        {
            MessageBox.Show(this, Localizer.Instance.Get("Settings_CmdNeedExe"), "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (AllowShellInterpretersCheck.IsChecked != true && ProcessRunner.IsShellInterpreter(candidate.ExecutablePath))
        {
            MessageBox.Show(this, Localizer.Instance.Get("ExtCmd_ShellBlocked"), "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        CmdTestButton.IsEnabled = false;
        try
        {
            byte[] samplePng;
            using (var bmp = new Bitmap(640, 360))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.White);
                    g.DrawRectangle(new Pen(Color.SteelBlue, 4), 20, 20, 600, 320);
                    g.DrawString("PrintSync command test", new Font("Segoe UI", 24), Brushes.Black, 60, 150);
                }
                using var ms = new MemoryStream();
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                samplePng = ms.ToArray();
            }

            var settings = new AppSettings
            {
                ExternalCommandTimeoutSeconds = ClampIntText(ExternalCmdTimeoutBox.Text, 60, 5, 3600),
                AllowShellInterpreters = AllowShellInterpretersCheck.IsChecked == true
            };
            var ctx = new ExportContext { PngBytes = samplePng, Width = 640, Height = 360, Title = "PrintSync test", Settings = settings };
            var handler = new ExternalCommandDestinationHandler(candidate);
            DestinationResult result = await handler.ExecuteAsync(ctx, CancellationToken.None);
            CmdTestResultText.Text = result.Message;
            MessageBox.Show(this, result.Message, Localizer.Instance.Get("Settings_CmdTest"), MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            CmdTestResultText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            CmdTestButton.IsEnabled = true;
        }
    }
}
