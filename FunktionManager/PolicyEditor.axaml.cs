using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PdfKnead.Core.Localization;
using PdfKnead.Core.Policy;
using PdfKnead.Localization;

namespace FunktionManager;

/// <summary>
/// Writes and reads the function file of an organization (<see cref="FeaturePolicy"/>): a card per ribbon tab with its functions, a tick
/// = allowed. Depends only on the core and the styles of the window.
/// </summary>
/// <remarks>
/// The names of the tabs and functions are those of <see cref="PolicyCatalog"/>, German texts that serve as the keys of the translation
/// (<see cref="Tr"/>); every text follows a switch of the language at once.
/// </remarks>
public sealed partial class PolicyEditor : UserControl
{
    // the kinds of use with their names in the language of the moment
    private static readonly (PolicyUsage Usage, Func<string> Name)[] Usages =
    [
        (PolicyUsage.Commercial, () => Tr.T("Gewerblich (Firma, auch selbstständig)")),
        (PolicyUsage.Authority, () => Tr.T("Behörde oder öffentliche Stelle")),
    ];

    // English for a tab whose own module translates it in PDF-Knead; the FunktionManager does not load that module
    private static readonly Dictionary<string, string> ModuleTabs = new()
    {
        ["E-Rechnung"] = "E-invoice",   // Andockstelle E-Rechnung (KONZEPT §5.24)
    };

    // where each tab stands: three columns of about the same height
    private static readonly Dictionary<string, int> Columns = new()
    {
        ["Start"] = 0, ["Formular"] = 0, ["E-Rechnung"] = 0,
        ["Seiten"] = 1, ["Einfügen"] = 1, ["Unterschrift"] = 1,
        ["Sicher"] = 2,
    };

    private readonly Dictionary<string, CheckBox> _boxes = [];
    private readonly List<(CheckBox Header, PolicyFunction[] Functions)> _headers = [];
    private HashSet<string> _unknown = [];
    private bool _updating;

    /// <summary>
    /// A message for the status line of the window: what gives its text in the language of the moment (the window asks again when the
    /// language is switched), whether it is a warning.
    /// </summary>
    public event Action<Func<string>, bool>? Said;

    public PolicyEditor()
    {
        Tr.AddEnglish(ModuleTabs);
        InitializeComponent();
        ShowUsages();
        // the entries of a box are plain texts: set anew in the new language, the choice kept
        Tr.Instance.PropertyChanged += (_, _) => ShowUsages();
        BuildTabs();
    }

    private void ShowUsages()
    {
        var chosen = Math.Max(0, UsageBox.SelectedIndex);
        UsageBox.ItemsSource = Usages.Select(u => u.Name()).ToList();
        UsageBox.SelectedIndex = chosen;
    }

    /// <summary>A text block whose text is the translation of a German text and follows a switch of the language.</summary>
    private static TextBlock Translated(string german)
    {
        var block = new TextBlock();
        block.Bind(TextBlock.TextProperty, (BindingBase)new T(german).ProvideValue(null!));
        return block;
    }

    /// <summary>The function file as set in the editor.</summary>
    public FeaturePolicy Policy => new()
    {
        Usage = Usages[Math.Max(0, UsageBox.SelectedIndex)].Usage,
        Organization = (OrganizationBox.Text ?? "").Trim(),
        Denied = _boxes.Where(b => b.Value.IsChecked != true).Select(b => b.Key).Concat(_unknown).ToHashSet(StringComparer.Ordinal),
    };

    /// <summary>The folder the FunktionManager lies in — beside PDF-Knead in every package, where the function file belongs.</summary>
    internal static string ProgramFolder => Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } folder ? folder : AppContext.BaseDirectory;

    /// <summary>
    /// At the start: the function file beside the FunktionManager (berechtigungen.json — it lies beside PDF-Knead, the same folder) is read
    /// and shown, so that an admin changes the file in force instead of starting from nothing; a damaged one is said, the ticks then show
    /// the default (everything allowed).
    /// </summary>
    /// <param name="folder">The folder to look in.</param>
    public void LoadBeside(string folder)
    {
        var load = FeaturePolicy.Load(folder);
        switch (load.State)
        {
            case PolicyLoadState.Loaded:
                Show(load.Policy!);
                var denied = load.Policy!.Denied.Count;
                Said?.Invoke(() => Tr.T("Gelesen: {0} neben dem FunktionManager — {1} Funktionen gesperrt.", FeaturePolicy.FileName, denied), false);
                break;
            case PolicyLoadState.Unreadable:
                Said?.Invoke(() => Tr.T("{0} neben dem FunktionManager ist nicht lesbar — die Häkchen zeigen die Vorgabe (alles erlaubt).", FeaturePolicy.FileName), true);
                break;
        }
    }

    /// <summary>Shows a function file.</summary>
    public void Show(FeaturePolicy policy)
    {
        OrganizationBox.Text = policy.Organization;
        UsageBox.SelectedIndex = Math.Max(0, Array.FindIndex(Usages, u => u.Usage == policy.Usage));
        _updating = true;
        // a part is ticked as its own entry says (its parent may be off: then it is only greyed)
        foreach (var (id, box) in _boxes) box.IsChecked = !policy.Denied.Contains(id);
        _updating = false;
        // ids of a later version: kept as they are when saving again
        _unknown = policy.Denied.Where(id => !_boxes.ContainsKey(id)).ToHashSet(StringComparer.Ordinal);
        RefreshParts();
        RefreshHeaders();
    }

    private void BuildTabs()
    {
        var stacks = Enumerable.Range(0, 3).Select(i =>
        {
            var stack = new StackPanel { Spacing = 14 };
            Grid.SetColumn(stack, i * 2);
            TabGrid.Children.Add(stack);
            return stack;
        }).ToArray();
        var next = 0;
        foreach (var (tab, functions) in PolicyCatalog.Tabs)
        {
            var column = Columns.TryGetValue(tab, out var c) ? c : next++ % 3;
            var list = new StackPanel();
            // the tab itself: ticks or clears all its functions, shows a dash when only some are allowed
            var title = Translated(tab);
            title.Classes.Add("tab");
            var header = new CheckBox { Content = title, IsChecked = true, MinHeight = 26 };
            header.Click += (_, _) => SetAll(functions, header.IsChecked == true);
            _headers.Add((header, functions));
            list.Children.Add(header);
            // every function its own box under the tab (decided on 22.11.2026: „Programm“ alone did not say that it switches the donation
            // window); only a tab whose one function is the whole tab (Formular: „Alle Funktionen“, an id ending in „.all“) is switched by its heading
            if (!HeadingIsSwitch(functions))
                foreach (var function in functions)
                {
                    // a part of another function stands indented under it and can be set only while that one is allowed
                    var name = Translated(function.Name);
                    name.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
                    var box = new CheckBox
                    {
                        Content = name, IsChecked = true, MinHeight = 24, Margin = new Thickness(function.Parent is null ? 18 : 40, 0, 0, 0),
                    };
                    box.IsCheckedChanged += (_, _) =>
                    {
                        RefreshParts();
                        if (!_updating) RefreshHeaders();
                    };
                    _boxes[function.Id] = box;
                    list.Children.Add(box);
                }
            else
                // a tab with one switch (Formular: everything at once): the tab heading is the switch
                _boxes[functions[0].Id] = header;
            stacks[column].Children.Add(new Border { Classes = { "card" }, Padding = new Thickness(14, 8, 14, 8), Child = list });
        }
    }

    /// <summary>Whether the tab heading itself is the switch: a tab whose one function stands for the whole tab (Formular).</summary>
    private static bool HeadingIsSwitch(PolicyFunction[] functions) => functions is [{ Id: var id }] && id.EndsWith(".all", StringComparison.Ordinal);

    private void SetAll(IEnumerable<PolicyFunction> functions, bool allowed)
    {
        _updating = true;
        foreach (var function in functions) _boxes[function.Id].IsChecked = allowed;
        _updating = false;
        RefreshHeaders();
    }

    /// <summary>A part of a function (<see cref="PolicyFunction.Parent"/>) can be set only while its parent is ticked.</summary>
    private void RefreshParts()
    {
        foreach (var function in PolicyCatalog.All)
            if (function.Parent is { } parent && _boxes.TryGetValue(function.Id, out var box) && _boxes.TryGetValue(parent, out var parentBox))
                box.IsEnabled = parentBox.IsChecked == true;
    }

    private void RefreshHeaders()
    {
        foreach (var (header, functions) in _headers)
        {
            if (HeadingIsSwitch(functions)) continue;
            var allowed = functions.Count(f => _boxes[f.Id].IsChecked == true);
            header.IsChecked = allowed == functions.Length ? true : allowed == 0 ? false : null;
        }
    }

    private void OnAllowAll(object? sender, RoutedEventArgs e) => SetAll(PolicyCatalog.All, true);

    private void OnDenyAll(object? sender, RoutedEventArgs e) => SetAll(PolicyCatalog.All, false);

    private static FilePickerFileType JsonFile => new(Tr.T("Funktionsdatei")) { Patterns = ["*.json"], MimeTypes = ["application/json"] };

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Tr.T("Funktionsdatei öffnen"), FileTypeFilter = [JsonFile], AllowMultiple = false });
        if (files.Count == 0) return;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            if (FeaturePolicy.Parse(copy.ToArray()) is not { } policy)
            {
                Said?.Invoke(() => Tr.T("Das ist keine lesbare Funktionsdatei (oder eine einer neueren Fassung)."), true);
                return;
            }
            Show(policy);
            var (name, denied) = (files[0].Name, policy.Denied.Count);
            Said?.Invoke(() => Tr.T("Geöffnet: {0} — {1} Funktionen gesperrt.", name, denied), false);
        }
        catch (IOException ex)
        {
            var reason = ex.Message;
            Said?.Invoke(() => Tr.T("Die Datei ließ sich nicht lesen: {0}", reason), true);
        }
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Tr.T("Funktionsdatei speichern"),
            // where it belongs: beside PDF-Knead, the folder of the FunktionManager
            SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(ProgramFolder),
            SuggestedFileName = FeaturePolicy.FileName,
            DefaultExtension = "json",
            FileTypeChoices = [JsonFile],
        });
        if (file is null) return;
        try
        {
            var policy = Policy;
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await stream.WriteAsync(policy.ToJson());
            var (name, denied) = (file.Name, policy.Denied.Count);
            if (name == FeaturePolicy.FileName)
                Said?.Invoke(() => Tr.T("Gespeichert: {0}, {1} Funktionen gesperrt.", name, denied), false);
            else
                Said?.Invoke(() => Tr.T("Gespeichert: {0}, {1} Funktionen gesperrt — PDF-Knead liest sie nur unter dem Namen {2}.", name, denied, FeaturePolicy.FileName), true);
        }
        catch (IOException ex)
        {
            var reason = ex.Message;
            Said?.Invoke(() => Tr.T("Die Datei ließ sich nicht speichern: {0}", reason), true);
        }
        catch (UnauthorizedAccessException)
        {
            Said?.Invoke(() => Tr.T("Dort darf nicht geschrieben werden — erst woanders speichern, dann mit Administratorrechten an seinen Platz kopieren."), true);
        }
    }
}
