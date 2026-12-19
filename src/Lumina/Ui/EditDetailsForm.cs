using System.Windows;
using System.Windows.Controls;
using Lumina.Library;
using Microsoft.Win32;

namespace Lumina;

/// <summary>
/// "Edit details": the form for typing a title's own name, year, summary, genres, poster and backdrop over what TMDB says. It only gathers what was
/// typed; <see cref="Overrides.Merge"/> decides what changed and the database keeps it.
/// </summary>
public static class EditDetailsForm
{
    /// <summary>What the form returned: the new override, or that the user chose to go back to TMDB's details entirely.</summary>
    public sealed record Result(MetaOverride? Details, bool Reset, string? PosterSource, string? BackdropSource);

    /// <summary>Null when cancelled or when the typed year is not a year (the user is told).</summary>
    public static Result? Show(Window owner, LibraryEntry en, MetaOverride? current)
    {
        Style S(string key) => (Style)Application.Current.FindResource(key);
        TextBox Box(string name, string text, string hint, double width = double.NaN, bool multiline = false)
        {
            var b = new TextBox { Style = S("Lumina.Input"), Text = text, Tag = hint, Margin = new Thickness(0, 4, 0, 14) };
            if (!double.IsNaN(width)) { b.Width = width; b.HorizontalAlignment = HorizontalAlignment.Left; }
            if (multiline) { b.AcceptsReturn = true; b.TextWrapping = TextWrapping.Wrap; b.MinHeight = 110; b.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; b.VerticalContentAlignment = VerticalAlignment.Top; }
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            return b;
        }
        TextBlock Label(string text) => new() { Text = text, Style = S("Lumina.Text.Label") };

        var title = Box("Title", en.Title, "Title");
        var year = Box("Year", en.Year?.ToString() ?? "", "Year", 120);
        var summary = Box("Summary", en.Overview ?? "", "Summary", multiline: true);
        var genres = Box("Genres", string.Join(", ", en.Genres), "Genres, separated by commas");

        // pictures: nothing chosen keeps the current one; a choice is copied only when the form is saved
        string? posterName = current?.Poster, backdropName = current?.Backdrop;   // what is saved now
        string? posterSource = null, backdropSource = null;                        // a file chosen in this form
        var posterText = new TextBlock { Style = S("Lumina.Text.Caption"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 };
        var backdropText = new TextBlock { Style = S("Lumina.Text.Caption"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 };
        void Describe()
        {
            posterText.Text = posterSource != null ? System.IO.Path.GetFileName(posterSource) : posterName != null ? "Your picture" : "From TMDB";
            backdropText.Text = backdropSource != null ? System.IO.Path.GetFileName(backdropSource) : backdropName != null ? "Your picture" : "From TMDB";
        }
        Describe();

        string? Pick(string what)
        {
            var dlg = new OpenFileDialog { Title = "Choose a " + what, Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp" };
            if (dlg.ShowDialog(owner) != true) return null;
            if (Db.CheckUserArt(dlg.FileName) is { } problem) { ConfirmDialog.Tell(owner, "Choose a " + what, problem); return null; }
            return dlg.FileName;
        }
        Button Small(string text, Action act)
        {
            var b = new Button { Content = text, Style = S("Lumina.Btn.Secondary"), Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) => { act(); Describe(); };
            return b;
        }
        StackPanel PictureRow(string what, TextBlock text, Action choose, Action clear)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 14) };
            row.Children.Add(Small("Choose...", choose));
            row.Children.Add(Small("Use TMDB's", clear));
            row.Children.Add(text);
            System.Windows.Automation.AutomationProperties.SetName(row, what);
            return row;
        }

        bool reset = false;
        var panel = new StackPanel { MinWidth = 480 };
        panel.Children.Add(Label("Title")); panel.Children.Add(title);
        panel.Children.Add(Label("Year")); panel.Children.Add(year);
        panel.Children.Add(Label("Summary")); panel.Children.Add(summary);
        panel.Children.Add(Label("Genres")); panel.Children.Add(genres);
        panel.Children.Add(Label("Poster"));
        panel.Children.Add(PictureRow("Poster", posterText,
            () => { if (Pick("poster") is { } f) posterSource = f; },
            () => { posterSource = null; posterName = null; }));
        panel.Children.Add(Label("Backdrop"));
        panel.Children.Add(PictureRow("Backdrop", backdropText,
            () => { if (Pick("backdrop") is { } f) backdropSource = f; },
            () => { backdropSource = null; backdropName = null; }));
        panel.Children.Add(new TextBlock { Text = "Empty a box to go back to what TMDB says for it. Your changes stay when Lumina refreshes the title.", Style = S("Lumina.Text.Caption"), TextWrapping = TextWrapping.Wrap });

        var dialog = ConfirmDialog.Form(owner, "Edit details", "Save", new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 620 }, 600);
        var resetBtn = new Button { Content = "Reset to TMDB", Style = S("Lumina.Btn.Secondary"), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = current != null };
        resetBtn.Click += (_, _) => { reset = true; dialog.DialogResult = true; };
        panel.Children.Add(resetBtn);

        // a year that is not a year keeps the form open, so nothing typed or chosen is lost
        dialog.Closing += (_, e) =>
        {
            if (dialog.DialogResult != true || reset || Overrides.TryParseYear(year.Text, out int? _)) return;
            e.Cancel = true;
            ConfirmDialog.Tell(dialog, Lang.T("Edit details"), Lang.T("The year should be four digits, such as 1984, or empty."));
            year.Focus();
        };

        if (dialog.ShowDialog() != true) return null;
        if (reset) return new Result(null, true, null, null);

        Overrides.TryParseYear(year.Text, out var typedYear);
        static string? Blank(string t) => string.IsNullOrWhiteSpace(t) ? null : t.Trim();
        var shown = new MetaOverride(Blank(en.Title), en.Year, Blank(en.Overview ?? ""), Overrides.ParseGenres(string.Join(", ", en.Genres)), current?.Poster, current?.Backdrop);
        var typed = new MetaOverride(Blank(title.Text), typedYear, Blank(summary.Text), Overrides.ParseGenres(genres.Text),
            posterSource != null ? Overrides.NewPicture : posterName, backdropSource != null ? Overrides.NewPicture : backdropName);
        return new Result(Overrides.Merge(current, shown, typed), false, posterSource, backdropSource);
    }
}
