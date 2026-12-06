using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PdfKnead.Core.Localization;
using PdfKnead.Core.Platform;

namespace FunktionManager;

/// <summary>
/// The FunktionManager: writes the function file of an organization (berechtigungen.json beside PDF-Knead) — which functions its users may
/// use, the kind of use, the name of the organization. Nothing of license keys; nothing is sent.
/// </summary>
/// <remarks>
/// The texts are translated as in PDF-Knead (<see cref="Tr"/>; German, English and the language files in the folder „languages“ beside
/// the program, the same folder PDF-Knead reads). The window starts in the language this user has chosen in PDF-Knead, without a choice
/// there in that of the system; the box in the head switches at once. The choice is not saved: the FunktionManager writes nothing but
/// the function file.
/// </remarks>
public sealed partial class MainWindow : Window
{
    private readonly List<Language> _languages = Languages.All(out _);
    private Func<string>? _said;
    private bool _warned;

    public MainWindow()
    {
        Tr.Use(StartLanguage(_languages, AppSettings.TryLoad(AppSettings.DefaultFile)?.Language));
        InitializeComponent();
        LanguageBox.ItemsSource = _languages;
        LanguageBox.SelectedItem = _languages.FirstOrDefault(l => l.Code == Tr.Current.Code);
        // the status line holds a sentence put together from parts: it is said again in the new language
        Tr.Instance.PropertyChanged += (_, _) => ShowStatus();
        Editor.Said += Say;
        Opened += (_, _) => FitToScreen();
        Say(() => Tr.T("Häkchen setzen, „Funktionsdatei speichern …“, die Datei neben PDF-Knead legen."));
        // a function file beside the FunktionManager (and so beside PDF-Knead) is read at once
        Editor.LoadBeside(PolicyEditor.ProgramFolder);
    }

    /// <summary>The language the window starts in.</summary>
    /// <param name="available">The languages there are; must contain English.</param>
    /// <param name="saved">The language code saved in the settings of PDF-Knead for this user; null = none.</param>
    /// <returns>The saved language if it is available, otherwise that of the system, otherwise English.</returns>
    internal static Language StartLanguage(IReadOnlyList<Language> available, string? saved) =>
        available.FirstOrDefault(l => l.Code == saved) ?? Languages.ForSystem(available);

    private void OnLanguage(object? sender, SelectionChangedEventArgs e)
    {
        if (LanguageBox.SelectedItem is Language language) Tr.Use(language);
    }

    /// <summary>Shows a message in the status line.</summary>
    /// <param name="message">Gives the text in the language of the moment; called again when the language is switched.</param>
    /// <param name="warn">Whether it is a warning.</param>
    private void Say(Func<string> message, bool warn = false)
    {
        _said = message;
        _warned = warn;
        ShowStatus();
    }

    private void ShowStatus()
    {
        if (_said is null) return;
        StatusText.Text = _warned ? "⚠ " + _said() : _said();
        StatusText.Classes.Set("warn", _warned);
        ToolTip.SetTip(StatusText, StatusText.Text);
    }

    /// <summary>On a small screen the window is not taller than the screen; the content scrolls.</summary>
    private void FitToScreen()
    {
        if (Screens.ScreenFromWindow(this) is not { } screen) return;
        var available = screen.WorkingArea.Height / screen.Scaling - 50;
        if (Bounds.Height <= available) return;
        SizeToContent = SizeToContent.Manual;
        Height = available;
        Position = new PixelPoint(Position.X, screen.WorkingArea.Y + 8);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
