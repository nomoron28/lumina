using System.Windows;
using System.Windows.Controls;
using Lumina.Library;

namespace Lumina;

/// <summary>The form for a smart playlist's name and rules. It checks what was typed and keeps the form open until it makes sense.</summary>
public static class SmartPlaylistForm
{
    /// <summary>The name and rules, or null when cancelled. <paramref name="takenNames"/> are other playlists' names.</summary>
    public static (string Name, SmartRules Rules)? Show(Window owner, string? name, SmartRules? current, IReadOnlyList<Collection> collections, IEnumerable<string> takenNames)
    {
        var rules = current ?? new SmartRules();
        Style S(string key) => (Style)Application.Current.FindResource(key);
        TextBlock Label(string text) => new() { Text = text, Style = S("Lumina.Text.Label") };
        TextBox Box(string accessibleName, string text, string hint, double width = double.NaN)
        {
            var b = new TextBox { Style = S("Lumina.Input"), Text = text, Tag = hint, Margin = new Thickness(0, 4, 0, 14) };
            if (!double.IsNaN(width)) { b.Width = width; b.HorizontalAlignment = HorizontalAlignment.Left; }
            System.Windows.Automation.AutomationProperties.SetName(b, accessibleName);
            return b;
        }
        ComboBox Choice(string accessibleName, (string Value, string Label)[] options, string selected)
        {
            var c = new ComboBox { Margin = new Thickness(0, 4, 0, 14), MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var (value, label) in options)
            {
                var item = new ComboBoxItem { Content = label, Tag = value };
                c.Items.Add(item);
                if (value == selected) c.SelectedItem = item;
            }
            if (c.SelectedItem == null && c.Items.Count > 0) c.SelectedIndex = 0;
            System.Windows.Automation.AutomationProperties.SetName(c, accessibleName);
            return c;
        }
        static string Of(ComboBox c) => (c.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        static string Num(object? n) => n?.ToString() ?? "";

        var nameBox = Box("Name", name ?? "", "Name of the playlist");
        var kind = Choice("Include", new[] { ("any", "Films and TV shows"), ("movie", "Films only"), ("show", "TV shows only") }, rules.Kind);
        var watched = Choice("Watched", new[] { ("any", "Watched or not"), ("unwatched", "Unwatched"), ("watched", "Watched"), ("inprogress", "Started, not finished") }, rules.Watched);
        var genre = Box("Genre", rules.Genre ?? "", "Any genre, or one such as Comedy (in your metadata language)");
        var yearFrom = Box("From year", Num(rules.YearFrom), "From year", 130);
        var yearTo = Box("To year", Num(rules.YearTo), "To year", 130);
        var years = new StackPanel { Orientation = Orientation.Horizontal };
        yearFrom.Margin = new Thickness(0, 4, 12, 14);
        years.Children.Add(yearFrom); years.Children.Add(yearTo);
        var score = Box("Lowest score", rules.MinRating is { } m ? m.ToString("0.#") : "", "Lowest TMDB score, 0 to 10", 220);
        var days = Box("Added in the last days", Num(rules.AddedWithinDays), "Added in the last ... days", 220);

        var inCollection = new List<(string Value, string Label)> { ("", "Any title") };
        inCollection.AddRange(collections.Select(c => (c.Id.ToString(), c.Name + (c.BoxSet ? " (box set)" : ""))));
        // a collection that was deleted since: keep the rule as it is (it matches nothing) instead of quietly turning it into "any title"
        if (rules.CollectionId is { } gone && collections.All(c => c.Id != gone)) inCollection.Add((gone.ToString(), "(this collection no longer exists)"));
        var collection = Choice("In collection", inCollection.ToArray(), rules.CollectionId?.ToString() ?? "");
        var sort = Choice("Order", SmartPlaylists.SortChoices, rules.Sort);
        var limit = Box("Number of titles", Num(rules.Limit), "No limit, or up to ... titles", 220);

        var panel = new StackPanel { MinWidth = 480 };
        foreach (var (label, control) in new (string, UIElement)[]
        {
            ("Name", nameBox), ("Include", kind), ("Watched", watched), ("Genre", genre), ("Years", years),
            ("Lowest score", score), ("Added in the last", days), ("In collection", collection), ("Order", sort), ("Number of titles", limit),
        })
        {
            panel.Children.Add(Label(label));
            panel.Children.Add(control);
        }
        panel.Children.Add(new TextBlock { Text = "Every rule you fill in must match. The playlist is worked out again each time you open or play it. A film plays its default version and a show plays its next episode.", Style = S("Lumina.Text.Caption"), TextWrapping = TextWrapping.Wrap });

        var dialog = ConfirmDialog.Form(owner, name == null ? "New smart playlist" : "Edit smart playlist", "Save", new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 620 }, 600);
        var taken = new HashSet<string>(takenNames, StringComparer.CurrentCultureIgnoreCase);

        SmartRules? built = null;
        string? Check()
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text)) return "Give the playlist a name.";
            if (taken.Contains(nameBox.Text.Trim())) return "Another playlist already uses that name.";
            if (!Whole(yearFrom.Text, out var yf) || !Whole(yearTo.Text, out var yt)) return "Years are whole numbers, such as 1990.";
            if (!Whole(days.Text, out var d)) return "Days are a whole number.";
            if (!Whole(limit.Text, out var l)) return "The number of titles is a whole number.";
            double? min = null;
            if (!string.IsNullOrWhiteSpace(score.Text))
            {
                if (!double.TryParse(score.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sv)) return "The lowest score is a number, such as 7.5.";
                min = sv;
            }
            long? col = long.TryParse(Of(collection), out var cid) ? cid : null;
            var r = new SmartRules
            {
                Kind = Of(kind), Watched = Of(watched), Genre = string.IsNullOrWhiteSpace(genre.Text) ? null : genre.Text.Trim(),
                YearFrom = yf, YearTo = yt, MinRating = min, AddedWithinDays = d, CollectionId = col, Sort = Of(sort), Limit = l,
            };
            if (SmartPlaylists.Problem(r) is { } problem) return problem;
            built = r;
            return null;
        }
        static bool Whole(string text, out int? n)
        {
            n = null;
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (!int.TryParse(text.Trim(), out var v)) return false;
            n = v;
            return true;
        }

        dialog.Closing += (_, e) =>
        {
            if (dialog.DialogResult != true) return;
            if (Check() is not { } problem) return;
            e.Cancel = true;   // keep what was typed
            ConfirmDialog.Tell(dialog, Lang.T("Smart playlist"), problem);
        };

        return dialog.ShowDialog() == true && built != null ? (nameBox.Text.Trim(), built) : null;
    }
}
