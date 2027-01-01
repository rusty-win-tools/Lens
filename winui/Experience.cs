using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly List<ResultPane> results = [];
    private int page;
    private bool reading;
    private bool Edited => results.Any(p => p.Dirty);

    private static TextBlock Note(string text) => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };

    private static Border Section(params UIElement[] children)
    {
        var content = new StackPanel { Spacing = 8 };
        foreach (var child in children) content.Children.Add(child);
        return Card(content);
    }

    private static Grid Vertical(FrameworkElement top, FrameworkElement content, FrameworkElement bottom)
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(content, 1);
        Grid.SetRow(bottom, 2);
        grid.Children.Add(top);
        grid.Children.Add(content);
        grid.Children.Add(bottom);
        return grid;
    }

    private void BuildPages()
    {
        ReceivePathsAsync = paths => ImportAsync("open", paths);
        AddResult("Text", "\uE8D2", "text", "Turn an image into editable text",
            "Choose sharp, upright text. Correct the transcription alongside its source.",
            "No text found. Try a sharper or larger selection.");
        AddResult("Table", "\uE80A", "table", "Turn columns into cells",
            "Select a tightly cropped table with clear gaps between columns. Check the grid before exporting.",
            "No cells found. Try a tighter selection or edit the table here.");
        AddResult("QR codes", "\uED14", "qr", "Read a QR code without opening it",
            "Include the whole square and a little space around it. Lens shows links as plain text.",
            "No QR code decoded. Include the entire square and its quiet margin.");

        BuildLensGuide();
        ConnectDrop();
        CanClosePreviewAsync = async () => !reading && (!Edited || await ConfirmDiscardAsync());
        AddAccelerator(VirtualKey.F8, VirtualKeyModifiers.None, async () => await GuardAsync(() => ImportAsync("region")));
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control, async () => await GuardAsync(() => ImportAsync("open")));
        AddAccelerator(VirtualKey.S, VirtualKeyModifiers.Control, async () => { if (hostIndex == page) await GuardAsync(() => ExportAsync(results[page], true)); });
        AddAccelerator(VirtualKey.C, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            async () => { if (hostIndex == page) await GuardAsync(() => ExportAsync(results[page], false)); });
    }

    private void AddResult(string title, string glyph, string format, string intro, string help, string empty)
    {
        int index = results.Count;
        var pane = new ResultPane(this, title, glyph, format, intro, help, empty);
        results.Add(pane);
        AddPage(title, glyph, pane.Body, () => { page = index; return Task.CompletedTask; }, pane.Commands);
    }

    private void ConnectDrop()
    {
        PageSurface.AllowDrop = true;
        PageSurface.DragOver += (_, e) =>
        {
            e.AcceptedOperation = !reading && e.DataView.Contains(StandardDataFormats.StorageItems)
                ? DataPackageOperation.Copy : DataPackageOperation.None;
            e.Handled = true;
        };
        PageSurface.Drop += async (_, e) =>
        {
            e.Handled = true;
            if (reading || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var deferral = e.GetDeferral();
            string? path = null;
            try
            {
                await GuardAsync(async () =>
                {
                    var files = await e.DataView.GetStorageItemsAsync();
                    if (files.Count == 1 && files[0] is StorageFile file && !string.IsNullOrEmpty(file.Path))
                        path = file.Path;
                    else Notify("Drop one local PNG, JPEG, BMP or WebP file.", InfoBarSeverity.Warning);
                });
            }
            finally { deferral.Complete(); }
            if (path != null) await GuardAsync(() => ImportAsync("open", [path]));
        };
    }

    private Task<bool> ConfirmDiscardAsync() => ConfirmAsync("Discard this result?",
        "The source preview, all three results and any unsaved edits will be removed from memory.", "Discard");

    private async Task RunAsync(string message, Func<Task> action)
    {
        if (reading) return;
        reading = true;
        foreach (var pane in results) pane.Progress(message);
        try { await action(); }
        finally
        {
            foreach (var pane in results) pane.Progress(null);
            reading = false;
        }
    }

    private Task ClearAsync() => RunAsync("Clearing…", async () =>
    {
        if (!await ConfirmDiscardAsync()) return;
        foreach (var pane in results) pane.Clear();
        HostMessage.IsOpen = false;
    });

    private Task ImportAsync(string op, string[]? paths = null) => RunAsync("Reading text, columns and QR codes…", async () =>
    {
        if (op == "open" && paths == null)
        {
            if (await OpenFileAsync(".png", ".jpg", ".jpeg", ".bmp", ".webp") is not string file) return;
            paths = [file];
        }
        if (Edited && !await ConfirmDiscardAsync()) return;
        var data = await CallAsync(new { op = op == "open" ? "import" : op, paths, hwnd = (long)Hwnd });
        if (data.TryGetProperty("cancelled", out _)) return;
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(data.GetProperty("preview").GetBytesFromBase64());
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        string status = $"{data.GetProperty("width")} × {data.GetProperty("height")} px";
        if (data.GetProperty("language").GetString() is { Length: > 0 } language)
            status += $"   ·   OCR {language}   ·   {data.GetProperty("words")} words";
        int codes = data.GetProperty("codes").GetInt32();
        status += $"   ·   {codes} QR";
        string? warning = data.GetProperty("warning").GetString();
        foreach (var pane in results) pane.Load(data, bitmap, status, warning);
        HostMessage.IsOpen = false;
        if (hostIndex >= results.Count || page == 0 && codes > 0 && results[0].Text.Length == 0)
            GoTo(codes > 0 && results[0].Text.Length == 0 ? 2 : 0);
    });

    private Task ExportAsync(ResultPane pane, bool save) => RunAsync(save ? "Saving a new file…" : "Copying…", async () =>
    {
        string text = pane.Text;
        if (text.Length == 0) { Notify("There is no result to export."); return; }
        if (save)
        {
            if (await OpenFolderAsync() is not string folder) return;
            if (await NameAsync(folder, pane.Format) is not string name) return;
            var data = await CallAsync(new { op = "save", folder, format = pane.Format, text, name });
            pane.MarkSaved();
            Notify($"Saved {data.GetProperty("path").GetString()}", InfoBarSeverity.Success);
        }
        else
        {
            await CallAsync(new { op = "copy", text });
            Notify("Copied the entire result.", InfoBarSeverity.Success);
        }
    });

    private sealed partial class ResultPane
    {
        private readonly TextBlock summary = Note("");
        private readonly TextBlock notice = Note("");
        private readonly TextBlock state = Caption("");
        private readonly TextBlock hint = Note("");
        private readonly TextBlock progress = Note("");
        private readonly ProgressRing ring = new() { Width = 24, Height = 24, IsActive = false };
        private readonly CheckBox compare = new() { Content = "Show source", IsChecked = true };
        private readonly CheckBox grid = new() { Content = "Grid view" };
        private readonly Image source = new() { Stretch = Stretch.Uniform };
        private readonly ScrollViewer viewer = new()
        {
            ZoomMode = ZoomMode.Enabled, MinZoomFactor = 1, MaxZoomFactor = 16,
            HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        private readonly ScrollViewer cells = new()
        {
            HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        private readonly ContentControl content = new()
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
        };
        private readonly Grid split = new();
        private readonly Border sourcePanel, resultPanel, loading, start, warning;
        private readonly Button clear, copy, save, tab;
        private readonly Grid workspace;
        private readonly Grid editArea = new();
        private readonly string title, empty;
        private TextBox? editor;
        private string original = "", rendered = "", saved = "";
        public string Format { get; }
        public Grid Body { get; }
        public ContentControl Commands { get; }
        public bool Dirty => editor != null && editor.Text != saved;
        public string Text => editor == null ? "" : editor.Text == rendered ? original : editor.Text.ReplaceLineEndings("\n");

        public ResultPane(MainWindow window, string title, string glyph, string format, string intro, string help, string empty)
        {
            owner = window;
            this.title = title;
            this.empty = empty;
            Format = format;
            clear = window.ActionButton("Clear", window.ClearAsync);
            var capture = window.ActionButton("Capture region", () => window.ImportAsync("region"), true);
            ToolTipService.SetToolTip(capture, "F8 · Drag to capture. Esc or right-click to cancel.");
            var open = window.ActionButton("Open image", () => window.ImportAsync("open"));
            ToolTipService.SetToolTip(open, "Choose an image (Ctrl+O)");
            Commands = new ContentControl
            {
                Content = RustyUi.Toolbar(clear, window.ActionButton("Paste image", () => window.ImportAsync("paste")), open, capture)
            };
            copy = window.ActionButton(format == "table" ? "Copy TSV" : "Copy all", () => window.ExportAsync(this, false), true);
            save = window.ActionButton(format == "table" ? "Save .tsv" : "Save .txt", () => window.ExportAsync(this, true));
            ToolTipService.SetToolTip(copy, "Copy the entire result (Ctrl+Shift+C)");
            ToolTipService.SetToolTip(save, "Choose a folder for a new UTF-8 file (Ctrl+S). Never replaces a file.");
            tab = window.ActionButton("Insert tab", () =>
            {
                if (editor != null)
                {
                    int pos = editor.SelectionStart;
                    editor.SelectedText = "\t";
                    editor.Select(pos + 1, 0);
                    editor.Focus(FocusState.Programmatic);
                }
                return Task.CompletedTask;
            });
            grid.Visibility = ShowIf(format == "table");
            grid.Click += (_, _) => SetMode();
            compare.Click += (_, _) => ShowSource();
            AutomationProperties.SetName(source, "Source image");
            AutomationProperties.SetName(viewer, "Zoom and pan the source image");
            AutomationProperties.SetName(cells, "Detected table");
            cells.SizeChanged += (_, _) => FitTable();
            BuildSource();
            Button Zoom(string icon, string label, float factor)
            {
                var button = IconButton(icon, label);
                button.Click += (_, _) =>
                {
                    if (factor == 0) viewer.ChangeView(0, 0, 1);
                    else viewer.ChangeView(null, null, Math.Clamp(viewer.ZoomFactor * factor, 1, 16));
                };
                return button;
            }
            var zoom = RustyUi.Toolbar(Zoom("\uE71F", "Zoom out", .7f), Zoom("\uE9A6", "Fit source", 0), Zoom("\uE8A3", "Zoom in", 1.45f));
            var level = RustyUi.Cell("1.0×", true, true);
            viewer.ViewChanged += (_, _) => level.Text = $"{viewer.ZoomFactor:F1}×";
            var image = RustyUi.Inset(viewer);
            image.Padding = new Thickness(0);
            sourcePanel = Card(Vertical(Row(Heading("Source"), level, zoom), image, sourceNote));
            sourcePanel.Padding = new Thickness(10);
            var result = new Grid { Children = { editArea, cells } };
            var actions = RustyUi.Toolbar(copy, save, tab);
            state.VerticalAlignment = VerticalAlignment.Center;
            resultPanel = Card(Vertical(actions, result, state));
            resultPanel.Padding = new Thickness(10);
            split.ColumnDefinitions.Add(new ColumnDefinition());
            split.ColumnDefinitions.Add(new ColumnDefinition());
            split.RowDefinitions.Add(new RowDefinition());
            split.RowDefinitions.Add(new RowDefinition());
            split.Children.Add(sourcePanel);
            split.Children.Add(resultPanel);
            split.SizeChanged += (_, _) => ShowSource();
            summary.VerticalAlignment = VerticalAlignment.Center;
            var modes = Row(new FontIcon { Glyph = glyph, FontSize = 16 }, summary, RustyUi.Toolbar(grid, compare));
            warning = RustyUi.Inset(Row(new FontIcon { Glyph = "\uE7BA", FontSize = 16 },
                new ScrollViewer { Content = notice, MaxHeight = 68 }, new Grid()));
            var heading = new StackPanel { Spacing = 6, Children = { modes, warning, gridPager } };
            workspace = Vertical(heading, split, hint);
            start = new Border { Child = new ScrollViewer { Content = new StackPanel
            {
                MaxWidth = 490, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 12,
                Children =
                {
                    RustyUi.Empty(glyph, intro, help),
                    Row(RustyUi.Badge("F8"), Note("Capture a region. Press Esc or right-click to cancel."), new Grid()),
                    Row(RustyUi.Badge("Ctrl+O"), Note("Open or drop a PNG, JPEG, BMP or WebP, or paste a bitmap."), new Grid()),
                    Note("Lens processes images on this PC and keeps no history. Guide includes the optional global shortcut.")
                }
            }, VerticalContentAlignment = VerticalAlignment.Center } };
            content.Content = new Grid { Children = { start, workspace } };
            loading = Card(Row(ring, progress, new Grid()));
            loading.VerticalAlignment = VerticalAlignment.Center;
            loading.HorizontalAlignment = HorizontalAlignment.Center;
            loading.Visibility = Visibility.Collapsed;
            Body = new Grid { Children = { content, loading } };
            Clear();
        }

        public void Progress(string? message)
        {
            Commands.IsEnabled = content.IsEnabled = message == null;
            loading.Visibility = ShowIf(message != null);
            ring.IsActive = message != null;
            progress.Text = message ?? "";
        }

        public void Clear()
        {
            start.Visibility = Visibility.Visible;
            workspace.Visibility = clear.Visibility = Visibility.Collapsed;
            original = rendered = saved = summary.Text = notice.Text = state.Text = hint.Text = "";
            source.Source = null;
            ResetTable();
            cells.Content = null;
            editArea.Children.Clear();
            editor = null;
        }

        public void Load(JsonElement data, BitmapImage image, string status, string? warning)
        {
            Clear();
            original = data.GetProperty(Format).GetString() ?? "";
            // A fresh control keeps Undo from resurfacing an earlier capture.
            editor = new TextBox
            {
                AcceptsReturn = true, Text = original, PlaceholderText = empty, IsSpellCheckEnabled = false,
                IsTextPredictionEnabled = false, FontSize = 15, Padding = new Thickness(12),
                TextWrapping = Format == "table" ? TextWrapping.NoWrap : TextWrapping.Wrap,
                VerticalContentAlignment = VerticalAlignment.Top
            };
            if (Format == "table")
            {
                editor.FontFamily = new FontFamily("Consolas");
                ScrollViewer.SetHorizontalScrollMode(editor, ScrollMode.Enabled);
                ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
            }
            AutomationProperties.SetName(editor, title + " result");
            editor.ContextFlyout = EditorMenu(editor);
            rendered = saved = editor.Text;
            editor.TextChanged += (_, _) => UpdateExport();
            editArea.Children.Add(editor);
            summary.Text = status;
            notice.Text = warning ?? "";
            this.warning.Visibility = ShowIf(!string.IsNullOrWhiteSpace(warning));
            source.Source = image;
            sourceWidth = data.GetProperty("width").GetInt32();
            sourceHeight = data.GetProperty("height").GetInt32();
            HideBand();
            if (Format == "table") bands = data.GetProperty("bands").Deserialize<int[][]>() ?? [];
            FitSource();
            viewer.ChangeView(0, 0, 1, true);
            start.Visibility = Visibility.Collapsed;
            workspace.Visibility = clear.Visibility = Visibility.Visible;
            grid.IsChecked = Format == "table" && original.Length > 0;
            ShowSource();
            SetMode();
            UpdateExport();
        }

        public void MarkSaved()
        {
            saved = editor?.Text ?? "";
            UpdateExport();
        }

        private void UpdateExport()
        {
            copy.IsEnabled = save.IsEnabled = editor?.Text.Length > 0;
            state.Text = Dirty ? "Unsaved edits" : Format switch
            {
                "qr" => "Plain text · links never opened",
                "table" => "Tab-separated values · UTF-8",
                _ => "Plain text · UTF-8"
            };
            if (editor?.Text != rendered) HideBand();
        }

        private void ShowSource()
        {
            bool visible = compare.IsChecked == true;
            bool stack = visible && split.ActualWidth < 680 && split.ActualHeight > 360;
            sourcePanel.Visibility = ShowIf(visible);
            split.ColumnSpacing = visible && !stack ? 12 : 0;
            split.RowSpacing = stack ? 12 : 0;
            split.ColumnDefinitions[0].Width = visible ? new GridLength(stack ? 1 : .8, GridUnitType.Star) : new GridLength(0);
            split.ColumnDefinitions[1].Width = stack ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            split.RowDefinitions[1].Height = stack ? new GridLength(1.25, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumn(resultPanel, stack ? 0 : 1);
            Grid.SetRow(resultPanel, stack ? 1 : 0);
        }

        private void SetMode()
        {
            bool showGrid = grid.IsChecked == true;
            editArea.Visibility = ShowIf(!showGrid);
            cells.Visibility = ShowIf(showGrid);
            tab.Visibility = ShowIf(Format == "table" && !showGrid);
            gridPager.Visibility = Visibility.Collapsed;
            cells.Content = null;
            hint.Text = Format switch
            {
                "table" when showGrid => "Select a row number to inspect its source, or a cell to edit the TSV. Review formulas before pasting.",
                "table" => "Use Insert tab between cells and Enter between rows. Review formulas before pasting.",
                "qr" => "Treat payloads as untrusted text. Codes are separated by a blank line. Binary data appears in hex.",
                _ => "Edit the transcription here. Table and QR results have separate editors."
            };
            if (!showGrid) return;
            DrawTable();
        }
    }
}
