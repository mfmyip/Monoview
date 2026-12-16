using Monoview.App.Viewer;
using Monoview.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Monoview.App;

/// <summary>
/// Redaction: marking areas, then saving a redacted copy. While marks are pending, saving, printing and closing say
/// that nothing has been removed yet, so an original is never mistaken for a redacted file.
/// </summary>
public sealed partial class MainWindow
{
    private Button? _redactSave, _redactClear;
    private bool _redacting;

    private void AddRedactionButtons()
    {
        _redactSave = new Button
        {
            Content = "Save redacted copy…", Height = 32, Margin = new Thickness(10, 0, 0, 0),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        _redactSave.Click += (_, _) => _ = SaveRedactedCopyAsync();
        _redactClear = new Button { Content = "Clear marks", Height = 32 };
        _redactClear.Click += (_, _) => CurrentView?.Viewer.SetRedactionMarks([]);
        MarkupBar.Children.Add(_redactSave);
        MarkupBar.Children.Add(_redactClear);
    }

    /// <summary>Shows the redaction buttons while there are marks, and says what the Redact tool does.</summary>
    private void UpdateRedactionControls()
    {
        if (_redactSave is null) return;
        int count = CurrentView?.Viewer.RedactionMarks.Count ?? 0;
        _redactSave.Visibility = _redactClear!.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (CurrentView?.Viewer.Tool == MarkupTool.Redact)
            _contextLabel!.Text = count == 0 ? "Drag over what to remove"
                : $"{count} marked. Click a mark to take it off";
        else if (count > 0 && _contextLabel!.Text.Length == 0)
            _contextLabel.Text = $"{count} marked for redaction";
    }

    private async Task MarkSelectionForRedactionAsync(DocumentView view)
    {
        if (!await view.Viewer.MarkSelectionForRedactionAsync())
            ShowError("Nothing was marked", "Monoview couldn't read where that text is. Use the Redact tool and drag over it instead.");
    }

    private bool HasRedactionMarks(DocumentView? view) => view?.Viewer.RedactionMarks.Count > 0;

    private void WarnMarksNotApplied()
    {
        if (!HasRedactionMarks(CurrentView)) return;
        ShowError("Nothing has been redacted yet",
            "The file still has everything under your marks. Use Save redacted copy in the markup bar to remove it.");
        ErrorBar.Severity = InfoBarSeverity.Warning;
    }

    private async Task SaveRedactedCopyAsync()
    {
        if (_redacting || CurrentView is not { } view || !HasRedactionMarks(view)) return;
        _redacting = true;
        try
        {
            int count = view.Viewer.RedactionMarks.Count;
            string areas = count == 1 ? "the marked area" : $"the {count} marked areas";
            if (!await ConfirmAsync("Save a redacted copy?",
                    $"The copy has a black box over {areas}. What was under it is removed for good.\n\n" +
                    "Every page of the copy becomes a picture. The copy has no selectable text, links, bookmarks, form " +
                    "fields, comments you can edit, signatures or password protection, and it can be much larger.\n\n" +
                    "Your original file does not change and still has everything. Look through the copy before you share it.",
                    "Choose a name…"))
                return;

            string source = view.Document.Path;
            var picker = new FileSavePicker { SuggestedFileName = $"{Path.GetFileNameWithoutExtension(source)} redacted" };
            picker.FileTypeChoices.Add("PDF document", new List<string> { ".pdf" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSaveFileAsync() is not { } file) return;

            // Read the marks only now: if the pages changed while the dialogs were up, they are no longer good.
            var marks = view.Viewer.RedactionMarks.ToList();
            if (TabOf(view) is null || marks.Count != count)
            {
                if (new FileInfo(file.Path) is { Exists: true, Length: 0 } unused) unused.Delete();
                ShowError("Not redacted: no copy was saved", "The document changed. Check your marks and try again.");
                return;
            }
            ShowInfo("Making the redacted copy…", sticky: true);
            try
            {
                await view.Document.SaveRedactedCopyAsync(marks, file.Path);
            }
            catch (Exception ex) when (ex is PdfException or IOException or UnauthorizedAccessException or OutOfMemoryException or ObjectDisposedException)
            {
                // The picker makes an empty file for a new name; don't leave it looking like a result.
                if (new FileInfo(file.Path) is { Exists: true, Length: 0 } empty) empty.Delete();
                ShowError("Not redacted: no copy was saved", ex.Message);
                return;
            }
            view.Viewer.SetRedactionMarks([]);
            if (!_benchmark) RecentFiles.Add(file.Path);
            await OpenFileAsync(file.Path);
            ShowInfo($"Saved {Path.GetFileName(file.Path)}. Look through it before you share it.", sticky: true);
        }
        finally
        {
            _redacting = false;
        }
    }
}
