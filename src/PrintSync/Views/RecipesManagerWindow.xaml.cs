using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Editor;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;

namespace PrintSync.Views;

/// <summary>Recipe manager for v2 linear recipes: list, metadata, hotkey, tray/MCP flags, step editor, import/export and test run.</summary>
public partial class RecipesManagerWindow : Window
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly List<CaptureRecipe> _recipes;
    private bool _loading;
    private bool _fileDialogBusy;
    private int _selectedRecipeIndex = -1;
    private int _selectedStepIndex = -1;

    public RecipesManagerWindow(IEnumerable<CaptureRecipe>? recipes)
    {
        InitializeComponent();
        _recipes = CaptureRecipe.NormalizeList(recipes);
        RefreshRecipesList(0);
    }

    /// <summary>Callback wired by MainWindow to execute a recipe (with real capture/destination handlers).</summary>
    public Func<CaptureRecipe, Task<RecipeRunResult>>? TestRecipeAsync { get; set; }

    public List<CaptureRecipe> Recipes => _recipes;

    private CaptureRecipe? SelectedRecipe => _selectedRecipeIndex >= 0 && _selectedRecipeIndex < _recipes.Count ? _recipes[_selectedRecipeIndex] : null;
    private RecipeStep? SelectedStep => SelectedRecipe is { } r && _selectedStepIndex >= 0 && _selectedStepIndex < r.Steps.Count ? r.Steps[_selectedStepIndex] : null;

    private void RefreshRecipesList(int selectIndex)
    {
        _loading = true;
        try
        {
            RecipesList.Items.Clear();
            foreach (CaptureRecipe r in _recipes)
            {
                string label = r.Name + (r.Hotkey.Length > 0 ? $"  [{r.Hotkey}]" : "") + (r.McpEnabled ? "  · MCP" : "");
                RecipesList.Items.Add(label);
            }
            if (_recipes.Count == 0) _selectedRecipeIndex = -1;
            else _selectedRecipeIndex = Math.Clamp(selectIndex, 0, _recipes.Count - 1);
            RecipesList.SelectedIndex = _selectedRecipeIndex;
        }
        finally { _loading = false; }
        LoadRecipeForm();
    }

    private void LoadRecipeForm()
    {
        CaptureRecipe? recipe = SelectedRecipe;
        EditorPanel.IsEnabled = recipe is not null;
        _loading = true;
        try
        {
            NameBox.Text = recipe?.Name ?? "";
            HotkeyBox.Text = recipe?.Hotkey ?? "";
            ShowInTrayCheck.IsChecked = recipe?.ShowInTrayMenu ?? true;
            McpEnabledCheck.IsChecked = recipe?.McpEnabled ?? false;
        }
        finally { _loading = false; }
        HotkeyHintText.Text = "";
        RefreshStepsList(recipe is { Steps.Count: > 0 } ? 0 : -1);
        TestButton.IsEnabled = recipe is not null && TestRecipeAsync is not null;
        FooterStatusText.Text = recipe is null ? Localizer.Instance.Get("Recipes_SelectHint") : "";
    }

    private void RefreshStepsList(int selectIndex)
    {
        CaptureRecipe? recipe = SelectedRecipe;
        _loading = true;
        try
        {
            StepsList.Items.Clear();
            if (recipe is not null)
            {
                for (int i = 0; i < recipe.Steps.Count; i++)
                {
                    RecipeStep step = recipe.Steps[i];
                    string label = $"{i + 1}. {step.Describe()}" + (step.OnError == "continue" ? "  (continue)" : "");
                    StepsList.Items.Add(label);
                }
            }
            if (recipe is null || recipe.Steps.Count == 0) _selectedStepIndex = -1;
            else _selectedStepIndex = Math.Clamp(selectIndex, 0, recipe.Steps.Count - 1);
            StepsList.SelectedIndex = _selectedStepIndex;
        }
        finally { _loading = false; }
        BuildStepEditor();
    }

    private void RecipesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (RecipesList.SelectedIndex == _selectedRecipeIndex) return;
        _selectedRecipeIndex = RecipesList.SelectedIndex;
        LoadRecipeForm();
    }

    private void StepsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (StepsList.SelectedIndex == _selectedStepIndex) return;
        _selectedStepIndex = StepsList.SelectedIndex;
        BuildStepEditor();
    }

    private void RecipeForm_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        CaptureRecipe? recipe = SelectedRecipe;
        if (recipe is null) return;
        string name = NameBox.Text.Trim();
        if (name.Length > 0) recipe.Name = name.Length > 40 ? name[..40] : name;
        string hotkeyText = (HotkeyBox.Text ?? "").Trim();
        if (hotkeyText.Length == 0)
        {
            recipe.Hotkey = "";
            HotkeyHintText.Text = "";
        }
        else if (HotkeyBinding.TryParse(hotkeyText, out HotkeyBinding binding) && binding.IsValid)
        {
            recipe.Hotkey = binding.ToString();
            HotkeyHintText.Text = "";
        }
        else
        {
            recipe.Hotkey = "";
            HotkeyHintText.Text = Localizer.Instance.Get("Recipes_HotkeyInvalid");
        }
        recipe.ShowInTrayMenu = ShowInTrayCheck.IsChecked == true;
        recipe.McpEnabled = McpEnabledCheck.IsChecked == true;
        UpdateSelectedRecipeLabel();
    }

    private void UpdateSelectedRecipeLabel()
    {
        CaptureRecipe? recipe = SelectedRecipe;
        if (recipe is null || _selectedRecipeIndex < 0 || _selectedRecipeIndex >= RecipesList.Items.Count) return;
        _loading = true;
        try
        {
            RecipesList.Items[_selectedRecipeIndex] = recipe.Name + (recipe.Hotkey.Length > 0 ? $"  [{recipe.Hotkey}]" : "") + (recipe.McpEnabled ? "  · MCP" : "");
        }
        finally { _loading = false; }
    }

    private void UpdateSelectedStepLabel()
    {
        RecipeStep? step = SelectedStep;
        if (step is null || _selectedStepIndex < 0 || _selectedStepIndex >= StepsList.Items.Count) return;
        _loading = true;
        try
        {
            StepsList.Items[_selectedStepIndex] = $"{_selectedStepIndex + 1}. {step.Describe()}" + (step.OnError == "continue" ? "  (continue)" : "");
        }
        finally { _loading = false; }
    }

    private void BuildStepEditor()
    {
        StepEditorPanel.Children.Clear();
        RecipeStep? step = SelectedStep;
        if (step is null)
        {
            StepEditorPanel.Children.Add(new TextBlock
            {
                Text = Localizer.Instance.Get("Recipes_StepsEmpty"),
                Foreground = FindResource("Dim") as Brush,
                FontSize = 11.5
            });
            return;
        }

        var loc = Localizer.Instance;
        AddCombo(loc.Get("Recipes_OnError"), ["abort", "continue"], () => step.OnError, v => { step.OnError = v; UpdateSelectedStepLabel(); });

        switch (step.Type)
        {
            case RecipeStep.TypeCapture:
                AddCombo(loc.Get("Recipes_Field_Mode"), RecipeStep.KnownModes, () => step.Mode, v => { step.Mode = v; UpdateSelectedStepLabel(); });
                AddInt(loc.Get("Recipes_Field_DelayMs"), () => step.DelayMs, v => { step.DelayMs = Math.Clamp(v, 0, 600_000); UpdateSelectedStepLabel(); });
                break;
            case RecipeStep.TypeDelay:
                AddInt(loc.Get("Recipes_Field_DelayMs"), () => step.DelayMs, v => { step.DelayMs = Math.Clamp(v, 0, 600_000); UpdateSelectedStepLabel(); });
                break;
            case RecipeStep.TypeRedact:
                AddCombo(loc.Get("Recipes_Field_Preset"), ["", "Email", "PhonePt", "Iban", "CreditCard"], () => step.PresetName, v => { step.PresetName = v; UpdateSelectedStepLabel(); });
                AddText(loc.Get("Recipes_Field_Pattern"), () => step.Pattern, v => { step.Pattern = v; UpdateSelectedStepLabel(); });
                AddCheck(loc.Get("Recipes_Field_UseRegex"), () => step.UseRegex, v => step.UseRegex = v);
                AddCombo(loc.Get("Recipes_Field_Effect"), ["Blackout", "Pixelate", "Blur"], () => step.Effect, v => { step.Effect = v; UpdateSelectedStepLabel(); });
                AddInt(loc.Get("Recipes_Field_Padding"), () => step.PaddingPx, v => { step.PaddingPx = Math.Clamp(v, 0, 50); UpdateSelectedStepLabel(); });
                AddCheck(loc.Get("Recipes_Field_FailNoMatch"), () => step.FailIfNoMatches, v => step.FailIfNoMatches = v);
                break;
            case RecipeStep.TypeAnnotate:
                AddCombo(loc.Get("Recipes_Field_Anchor"), RecipeStep.KnownAnchors, () => step.RelativeAnchor, v => { step.RelativeAnchor = v; UpdateSelectedStepLabel(); });
                AddInt(loc.Get("Recipes_Field_OffsetX"), () => step.OffsetX, v => { step.OffsetX = v; UpdateSelectedStepLabel(); });
                AddInt(loc.Get("Recipes_Field_OffsetY"), () => step.OffsetY, v => { step.OffsetY = v; UpdateSelectedStepLabel(); });
                AddText(loc.Get("Recipes_Field_Watermark"), () => FindWatermark(step)?.Text ?? "", v => SetWatermarkText(step, v));
                AddInt(loc.Get("Recipes_Field_WatermarkSize"), () => (int)Math.Round(FindWatermark(step)?.FontSize ?? 28f), v => SetWatermarkSize(step, v));
                break;
            case RecipeStep.TypeEffect:
                AddCombo(loc.Get("Recipes_Field_EffectName"), RecipeStep.KnownEffectNames, () => step.EffectName, v => { step.EffectName = v; UpdateSelectedStepLabel(); });
                AddInt(loc.Get("Recipes_Field_Param1"), () => step.EffectParam1, v => { step.EffectParam1 = Math.Clamp(v, 0, 16_384); UpdateSelectedStepLabel(); });
                AddInt(loc.Get("Recipes_Field_Param2"), () => step.EffectParam2, v => { step.EffectParam2 = Math.Clamp(v, 0, 16_384); UpdateSelectedStepLabel(); });
                AddText(loc.Get("Recipes_Field_Color"), () => step.EffectColor, v => step.EffectColor = v);
                break;
            case RecipeStep.TypeOcr:
                AddCombo(loc.Get("Recipes_Field_Target"), ["clipboard", "status"], () => step.Target, v => { step.Target = v; UpdateSelectedStepLabel(); });
                break;
            case RecipeStep.TypeDestination:
                AddText(loc.Get("Recipes_Field_Destination"), () => step.DestinationId, v => { step.DestinationId = v; UpdateSelectedStepLabel(); });
                break;
            case RecipeStep.TypeUserPrompt:
                AddText(loc.Get("Recipes_Field_Prompt"), () => step.PromptText, v => { step.PromptText = v; UpdateSelectedStepLabel(); });
                AddCheck(loc.Get("Recipes_Field_AutoConfirm"), () => step.AutoConfirmInHeadless, v => step.AutoConfirmInHeadless = v);
                break;
        }
    }

    private static Annotation? FindWatermark(RecipeStep step) =>
        step.Annotations?.FirstOrDefault(a => a.Kind == AnnotationKind.Text);

    private void SetWatermarkText(RecipeStep step, string text)
    {
        step.Annotations ??= [];
        Annotation? existing = FindWatermark(step);
        if (string.IsNullOrWhiteSpace(text))
        {
            step.Annotations.RemoveAll(a => a.Kind == AnnotationKind.Text);
            UpdateSelectedStepLabel();
            return;
        }
        if (existing is null)
        {
            step.Annotations.Add(EditorDocument.Sanitize(new Annotation
            {
                Kind = AnnotationKind.Text,
                Text = text,
                X = 0, Y = 0, Width = 260, Height = 40,
                Color = "#FFFFFFFF", FontSize = 28f
            }));
        }
        else
        {
            int index = step.Annotations.IndexOf(existing);
            step.Annotations[index] = EditorDocument.Sanitize(existing with { Text = text });
        }
        UpdateSelectedStepLabel();
    }

    private void SetWatermarkSize(RecipeStep step, int size)
    {
        Annotation? existing = FindWatermark(step);
        if (existing is null) return;
        int index = step.Annotations!.IndexOf(existing);
        step.Annotations[index] = EditorDocument.Sanitize(existing with { FontSize = Math.Clamp(size, 6, 144) });
        UpdateSelectedStepLabel();
    }

    private void AddText(string label, Func<string> get, Action<string> set)
    {
        StepEditorPanel.Children.Add(new TextBlock { Text = label, Foreground = FindResource("Muted") as Brush, FontSize = 11, Margin = new Thickness(0, 6, 0, 3) });
        var box = new TextBox { Text = get() ?? "" };
        box.TextChanged += (_, _) => set(box.Text);
        StepEditorPanel.Children.Add(box);
    }

    private void AddInt(string label, Func<int> get, Action<int> set)
    {
        StepEditorPanel.Children.Add(new TextBlock { Text = label, Foreground = FindResource("Muted") as Brush, FontSize = 11, Margin = new Thickness(0, 6, 0, 3) });
        var box = new TextBox { Text = get().ToString(System.Globalization.CultureInfo.InvariantCulture) };
        box.TextChanged += (_, _) =>
        {
            if (int.TryParse(box.Text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int value))
                set(value);
        };
        StepEditorPanel.Children.Add(box);
    }

    private void AddCheck(string label, Func<bool> get, Action<bool> set)
    {
        var check = new CheckBox { Content = label, IsChecked = get(), Foreground = FindResource("Text") as Brush, Margin = new Thickness(0, 8, 0, 0) };
        check.Checked += (_, _) => set(true);
        check.Unchecked += (_, _) => set(false);
        StepEditorPanel.Children.Add(check);
    }

    private void AddCombo(string label, string[] options, Func<string> get, Action<string> set)
    {
        StepEditorPanel.Children.Add(new TextBlock { Text = label, Foreground = FindResource("Muted") as Brush, FontSize = 11, Margin = new Thickness(0, 6, 0, 3) });
        var combo = new ComboBox { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (string option in options) combo.Items.Add(option);
        string current = get() ?? "";
        combo.SelectedItem = options.FirstOrDefault(o => o.Equals(current, StringComparison.OrdinalIgnoreCase)) ?? options.FirstOrDefault();
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is string value) set(value);
        };
        StepEditorPanel.Children.Add(combo);
    }

    private void NewRecipe_Click(object sender, RoutedEventArgs e)
    {
        if (_recipes.Count >= 20) return;
        var recipe = CaptureRecipe.Sanitize(new CaptureRecipe
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"Recipe {_recipes.Count + 1}",
            Mode = CaptureRecipe.ModeRegion,
            PostAction = CaptureRecipe.PostCopy,
            Steps =
            [
                new RecipeStep { Type = RecipeStep.TypeCapture, Mode = "region" },
                new RecipeStep { Type = RecipeStep.TypeDestination, DestinationId = "copy_image" }
            ]
        });
        if (recipe is null) return;
        _recipes.Add(recipe);
        RefreshRecipesList(_recipes.Count - 1);
    }

    private void DuplicateRecipe_Click(object sender, RoutedEventArgs e)
    {
        CaptureRecipe? source = SelectedRecipe;
        if (source is null || _recipes.Count >= 20) return;
        CaptureRecipe copy = source.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = (source.Name + " copy");
        if (copy.Name.Length > 40) copy.Name = copy.Name[..40];
        copy.Hotkey = "";
        _recipes.Add(copy);
        RefreshRecipesList(_recipes.Count - 1);
    }

    private void DeleteRecipe_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRecipe is null) return;
        int index = _selectedRecipeIndex;
        _recipes.RemoveAt(index);
        RefreshRecipesList(Math.Min(index, Math.Max(0, _recipes.Count - 1)));
    }

    private void AddStep_Click(object sender, RoutedEventArgs e)
    {
        CaptureRecipe? recipe = SelectedRecipe;
        if (recipe is null || recipe.Steps.Count >= 50) return;
        string type = (StepTypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? RecipeStep.TypeCapture;
        var step = new RecipeStep { Type = type };
        if (type == RecipeStep.TypeDestination) step.DestinationId = "copy_image";
        RecipeStep? clean = RecipeStep.Sanitize(step);
        if (clean is null) return;
        recipe.Steps.Add(clean);
        RefreshStepsList(recipe.Steps.Count - 1);
    }

    private void RemoveStep_Click(object sender, RoutedEventArgs e)
    {
        CaptureRecipe? recipe = SelectedRecipe;
        if (recipe is null || SelectedStep is null) return;
        int index = _selectedStepIndex;
        recipe.Steps.RemoveAt(index);
        RefreshStepsList(Math.Min(index, Math.Max(0, recipe.Steps.Count - 1)));
    }

    private void MoveStepUp_Click(object sender, RoutedEventArgs e) => MoveSelectedStep(-1);
    private void MoveStepDown_Click(object sender, RoutedEventArgs e) => MoveSelectedStep(1);

    private void MoveSelectedStep(int delta)
    {
        CaptureRecipe? recipe = SelectedRecipe;
        if (recipe is null || SelectedStep is null) return;
        int index = _selectedStepIndex;
        int target = index + delta;
        if (target < 0 || target >= recipe.Steps.Count) return;
        (recipe.Steps[index], recipe.Steps[target]) = (recipe.Steps[target], recipe.Steps[index]);
        RefreshStepsList(target);
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_fileDialogBusy) return;
        CaptureRecipe? recipe = SelectedRecipe;
        if (recipe is null) return;
        var dialog = new SaveFileDialog
        {
            Title = Localizer.Instance.Get("Recipes_Export"),
            Filter = "PrintSync recipe (*.psrecipe.json)|*.psrecipe.json|JSON (*.json)|*.json",
            DefaultExt = ".psrecipe.json",
            FileName = recipe.Name + ".psrecipe.json",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true) return;
        _fileDialogBusy = true;
        try
        {
            string json = JsonSerializer.Serialize(recipe.Clone(), JsonOptions);
            await File.WriteAllTextAsync(dialog.FileName, json);
            FooterStatusText.Text = Localizer.Instance.Get("Recipes_Exported");
        }
        catch (Exception ex)
        {
            AppLog.Error("Recipe export failed", ex);
            MessageBox.Show(this, ex.Message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _fileDialogBusy = false;
        }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_fileDialogBusy || _recipes.Count >= 20) return;
        var dialog = new OpenFileDialog
        {
            Title = Localizer.Instance.Get("Recipes_Import"),
            Filter = "PrintSync recipe (*.psrecipe.json;*.json)|*.psrecipe.json;*.json",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        _fileDialogBusy = true;
        try
        {
            string raw = await File.ReadAllTextAsync(dialog.FileName);
            CaptureRecipe? parsed = JsonSerializer.Deserialize<CaptureRecipe>(raw, JsonOptions);
            CaptureRecipe? clean = CaptureRecipe.Sanitize(parsed);
            if (clean is null)
            {
                MessageBox.Show(this, Localizer.Instance.Get("Recipes_ImportInvalid"), "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var risky = new List<string>();
            foreach (RecipeStep step in clean.Steps)
            {
                if (step.Type == RecipeStep.TypeDestination && step.DestinationId.StartsWith("external:", StringComparison.OrdinalIgnoreCase))
                    risky.Add("• " + step.Describe());
                else if (step.Type == RecipeStep.TypeUserPrompt && step.PromptText.Length > 0)
                    risky.Add("• " + step.Describe());
            }
            if (risky.Count > 0 &&
                MessageBox.Show(this, Localizer.Instance.Format("Recipes_ImportSecurity", string.Join("\n", risky)),
                    Localizer.Instance.Get("Recipes_Import"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            clean.Id = Guid.NewGuid().ToString("N");
            if (_recipes.Any(r => r.Name.Equals(clean.Name, StringComparison.OrdinalIgnoreCase)))
                clean.Name = (clean.Name + " imported").Length > 40 ? (clean.Name + " imported")[..40] : clean.Name + " imported";
            _recipes.Add(clean);
            RefreshRecipesList(_recipes.Count - 1);
            FooterStatusText.Text = Localizer.Instance.Format("Recipes_Imported", clean.Name);
        }
        catch (Exception ex)
        {
            AppLog.Error("Recipe import failed", ex);
            MessageBox.Show(this, Localizer.Instance.Format("Recipes_ImportInvalid") + "\n" + ex.Message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _fileDialogBusy = false;
        }
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        CaptureRecipe? recipe = SelectedRecipe;
        if (recipe is null || TestRecipeAsync is null) return;
        CaptureRecipe? clean = CaptureRecipe.Sanitize(recipe.Clone());
        if (clean is null) return;
        TestButton.IsEnabled = false;
        TestStatusText.Text = Localizer.Instance.Get("Recipes_TestRunning");
        try
        {
            RecipeRunResult result = await TestRecipeAsync(clean);
            long total = result.StepsLog.Sum(l => l.ElapsedMs);
            TestStatusText.Text = result.Success
                ? Localizer.Instance.Format("Recipes_TestOk", total)
                : result.Cancelled
                    ? Localizer.Instance.Get("Recipes_TestCancelled")
                    : Localizer.Instance.Format("Recipes_TestFailed", result.Error ?? "");
        }
        catch (Exception ex)
        {
            TestStatusText.Text = Localizer.Instance.Format("Recipes_TestFailed", ex.Message);
        }
        finally
        {
            TestButton.IsEnabled = TestRecipeAsync is not null;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_recipes.Any(r => string.IsNullOrWhiteSpace(r.Name)))
        {
            MessageBox.Show(this, Localizer.Instance.Get("Recipes_NameRequired"), "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
