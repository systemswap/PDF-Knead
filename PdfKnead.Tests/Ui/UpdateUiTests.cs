using Avalonia.Controls;
using Avalonia.VisualTree;
using PdfKnead.Services;
using PdfKnead.ViewModels;
using PdfKnead.Views;

namespace PdfKnead.Tests.Ui;

/// <summary>
/// The updates in the window (KONZEPT §5.26): the quiet hint below the ribbon follows the state of the updates — „Laden“ for a version
/// found, „Jetzt neu starten“ when it waits, „Später“ hides it; the card in the settings with the switch, the installed and the newer
/// version and the update itself. No request leaves the test (the automatic check runs only from the start of the real program).
/// </summary>
[Collection(nameof(UiCollection))]
public sealed class UpdateUiTests
{
    [Fact]
    public void UpdateHint_FollowsTheState_LaterHidesIt()
    {
        UiSession.Run(() =>
        {
            var updates = PdfKnead.Services.Updates.Instance;
            var (state, message) = (updates.State, updates.Message);
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
            window.Show();
            try
            {
                UiSession.Capture(window);
                var bar = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "UpdateBar");
                Assert.False(bar.IsVisible);
                updates.State = UpdateState.Available;
                updates.Message = "PDF-Knead 9.9.9 ist verfügbar.";
                UiSession.Capture(window);
                Assert.True(bar.IsVisible);
                Button Shown(string text) => bar.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content as string == Tr.T(text));
                Assert.NotNull(Shown("Laden"));
                Assert.Contains(bar.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "PDF-Knead 9.9.9 ist verfügbar.");
                updates.State = UpdateState.Ready;
                UiSession.Capture(window);
                Assert.NotNull(Shown("Jetzt neu starten"));
                Assert.DoesNotContain(bar.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && b.Content as string == Tr.T("Laden"));
                vm.LaterUpdateCommand.Execute(null);
                UiSession.Capture(window);
                Assert.False(bar.IsVisible);
                // the settings: the card with the switch, in the tab „Updates und Datenschutz“
                vm.ShowBackstageCommand.Execute(BackstagePage.Settings);
                SettingsTabsUiTests.Select(window, "UpdateSettingsTab");
                UiSession.Capture(window);
                Assert.Single(window.GetVisualDescendants().OfType<CheckBox>(), c => c.Name == "UpdateCheckOption");
            }
            finally
            {
                updates.State = state;
                updates.Message = message;
                window.Close();
            }
        });
    }

    /// <summary>
    /// The settings name the installed version and, once one is found, the newer one — and offer the update right there: „Jetzt
    /// aktualisieren“ (the command of „Laden“ in the hint), then „Jetzt neu starten“; without a newer version neither shows.
    /// </summary>
    [Fact]
    public void SettingsCard_NamesBothVersions_AndOffersTheUpdateThere()
    {
        UiSession.Run(() =>
        {
            var updates = PdfKnead.Services.Updates.Instance;
            var (state, message, found) = (updates.State, updates.Message, updates.Found);
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
            window.Show();
            try
            {
                updates.State = UpdateState.Idle;
                updates.Found = null;
                vm.ShowBackstageCommand.Execute(BackstagePage.Settings);
                SettingsTabsUiTests.Select(window, "UpdateSettingsTab");
                UiSession.Capture(window);
                T Named<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
                Assert.Equal(PdfKnead.Core.Platform.AppVersion.Display, Named<TextBlock>("InstalledVersionText").Text);
                Assert.True(Named<TextBlock>("InstalledVersionText").IsEffectivelyVisible);
                Assert.False(Named<TextBlock>("NewVersionText").IsEffectivelyVisible);
                Assert.False(Named<Button>("UpdateNowButton").IsEffectivelyVisible);
                Assert.False(Named<Button>("UpdateRestartButton").IsEffectivelyVisible);

                // a newer version is found: named next to the installed one, with the update
                updates.Found = new PdfKnead.Core.Updates.UpdateManifest(PdfKnead.Core.Updates.UpdateVersion.Parse("9.9.9-beta")!.Value, "2026-12-05", "Neu: alles.", []);
                updates.State = UpdateState.Available;
                updates.Message = "PDF-Knead 9.9.9 beta ist verfügbar.";
                var shot = UiSession.Capture(window);
                if (UiSession.ScreenshotFolder() is { } folder) shot.Save(Path.Combine(folder, "einstellungen-update.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                Assert.True(Named<TextBlock>("NewVersionText").IsEffectivelyVisible);
                Assert.Equal("9.9.9 beta", Named<TextBlock>("NewVersionText").Text);
                var now = Named<Button>("UpdateNowButton");
                Assert.True(now.IsEffectivelyVisible);
                Assert.Equal(Tr.T("Jetzt aktualisieren"), now.Content as string);
                Assert.Same(vm.DownloadUpdateCommand, now.Command);
                Assert.True(Named<TextBlock>("UpdateNotesText").IsEffectivelyVisible);
                Assert.Equal("Neu: alles.", Named<TextBlock>("UpdateNotesText").Text);
                Assert.False(Named<Button>("UpdateRestartButton").IsEffectivelyVisible);

                // loaded: the restart takes the place of the update, the version stays named
                updates.State = UpdateState.Ready;
                UiSession.Capture(window);
                Assert.False(now.IsEffectivelyVisible);
                var restart = Named<Button>("UpdateRestartButton");
                Assert.True(restart.IsEffectivelyVisible);
                Assert.Same(vm.RestartForUpdateCommand, restart.Command);
                Assert.Equal("9.9.9 beta", Named<TextBlock>("NewVersionText").Text);

                // the program folder cannot be written: only the download page
                updates.State = UpdateState.ManualOnly;
                UiSession.Capture(window);
                Assert.True(Named<Button>("UpdatePageButton").IsEffectivelyVisible);
                Assert.False(restart.IsEffectivelyVisible);
                Assert.False(now.IsEffectivelyVisible);
            }
            finally
            {
                updates.Found = found;
                updates.State = state;
                updates.Message = message;
                window.Close();
            }
        });
    }
}
