using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private async Task<string?> NameAsync(string folder, string format)
    {
        if (hostDialog) return null;
        var suffix = format == "table" ? ".tsv" : ".txt";
        var name = new TextBox { Header = "File name", MaxLength = 80,
            Text = format switch { "table" => "Table", "qr" => "QR codes", _ => "Text" } };
        var destination = Note(folder);
        destination.IsTextSelectionEnabled = true;
        var content = new StackPanel { Spacing = 8, Children =
        {
            Caption("Folder"), RustyUi.Inset(new ScrollViewer { Content = destination, MaxHeight = 110 }),
            name, Note($"A UTF-8 {suffix} copy will be created. If the name is taken, a number will be added.")
        }};
        var prompt = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
            Title = "Save a new file", PrimaryButtonText = "Save",
            CloseButtonText = "Cancel", Content = content, DefaultButton = ContentDialogButton.Close };
        name.TextChanged += (_, _) => prompt.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text);
        hostDialog = true;
        try { return await prompt.ShowAsync() == ContentDialogResult.Primary ? name.Text : null; }
        finally { hostDialog = false; }
    }

    private void BuildLensGuide()
    {
        Grid Shortcut(string key, string action) => RustyUi.Cells((RustyUi.Badge(key), 1), (Note(action), 1.7));
        var capture = Section(Heading("Choose a region"),
            Note("Press F8 in Lens, then drag on the frozen desktop. Press Esc or right-click to cancel."),
            CaptureToggle(), Note("The global shortcut is off by default and works only while Lens is running."));
        var shortcuts = Section(Heading("Shortcuts"),
            Shortcut("Ctrl+O", "Open a local PNG, JPEG, BMP or WebP"),
            Shortcut("Ctrl+1 / 2 / 3", "Text, table or QR codes"),
            Shortcut("Ctrl+Shift+C", "Copy the whole result"),
            Shortcut("Ctrl+S", "Save a new UTF-8 file"));
        var review = RustyUi.Tiles(new[]
        {
            Section(Heading("Text"), Note("Text and Table need an installed Windows OCR language. Check handwriting, rotated text, low contrast and small letters. Zoom with the wheel, drag to pan and double-click to fit.")),
            Section(Heading("Table"), Note("A tight crop helps infer columns. Select a row number to locate the original row before editing. Select a cell or turn off Grid view to correct the TSV. Check merged cells, wrapping and formulas.")),
            Section(Heading("QR codes"), Note("QR decoding works without OCR. Treat links and formulas as untrusted text. Lens never opens them. Codes are separated by blank lines. Non-UTF-8 data or NUL bytes appear in hexadecimal."))
        }, 228, 3);
        var privacy = Section(Heading("Local processing"),
            Note("Choose files up to 256 MiB, 40 megapixels and 32,768 pixels per side. Large images may use a reduced preview. Clear removes the in-memory preview and results. Clipboard and saved copies are outside Lens."));
        AddPage("Guide", "\uE897", new ScrollViewer { Content = new StackPanel
            { Spacing = 12, Padding = new Thickness(0, 0, 6, 0), Children = { RustyUi.Pair(capture, shortcuts, 680), review, privacy } } },
            commands: RustyUi.Toolbar(ActionButton("Open image", () => ImportAsync("open")),
                ActionButton("Capture region", () => ImportAsync("region"), true)));
    }

    private sealed partial class ResultPane
    {
        private readonly MainWindow owner;
        private readonly Grid gridPager = new();
        private readonly Grid preview = new();
        private readonly TextBlock sourceNote = Caption("In-memory preview");
        private readonly Rectangle highlight = new()
        {
            Stroke = new SolidColorBrush(Colors.DeepSkyBlue), StrokeThickness = 2, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = Visibility.Collapsed
        };
        private int sourceWidth, sourceHeight, currentBand = -1, firstRow, firstColumn;
        private int[][] bands = [];

        private MenuFlyout EditorMenu(TextBox field)
        {
            var menu = new MenuFlyout();
            MenuFlyoutItem Item(string label, Action action)
            {
                var item = new MenuFlyoutItem { Text = label };
                item.Click += (_, _) => action();
                menu.Items.Add(item);
                return item;
            }
            var undo = Item("Undo", field.Undo);
            var redo = Item("Redo", field.Redo);
            menu.Items.Add(new MenuFlyoutSeparator());
            var cut = Item("Cut", field.CutSelectionToClipboard);
            var selected = Item("Copy selection", field.CopySelectionToClipboard);
            var paste = Item("Paste", field.PasteFromClipboard);
            Item("Select all", field.SelectAll);
            menu.Items.Add(new MenuFlyoutSeparator());
            var all = new MenuFlyoutItem { Text = "Copy entire result", KeyboardAcceleratorTextOverride = "Ctrl+Shift+C" };
            var file = new MenuFlyoutItem { Text = "Save as…", KeyboardAcceleratorTextOverride = "Ctrl+S" };
            all.Click += async (_, _) => await owner.GuardAsync(() => owner.ExportAsync(this, false));
            file.Click += async (_, _) => await owner.GuardAsync(() => owner.ExportAsync(this, true));
            menu.Items.Add(all);
            menu.Items.Add(file);
            menu.Opening += (_, _) =>
            {
                undo.IsEnabled = field.CanUndo;
                redo.IsEnabled = field.CanRedo;
                cut.IsEnabled = selected.IsEnabled = field.SelectionLength > 0;
                paste.IsEnabled = field.CanPasteClipboardContent;
                all.IsEnabled = file.IsEnabled = field.Text.Length > 0;
            };
            return menu;
        }

        private void BuildSource()
        {
            source.Stretch = Stretch.Fill;
            preview.Children.Add(source);
            preview.Children.Add(highlight);
            viewer.Content = preview;
            viewer.HorizontalContentAlignment = HorizontalAlignment.Center;
            viewer.VerticalContentAlignment = VerticalAlignment.Center;
            viewer.SizeChanged += (_, _) => FitSource();
            viewer.ViewChanged += (_, _) => highlight.StrokeThickness = 2 / viewer.ZoomFactor;
            source.DoubleTapped += (_, e) => { viewer.ChangeView(0, 0, 1); e.Handled = true; };
            Point start = default;
            uint? pointer = null;
            double x = 0, y = 0;
            source.PointerPressed += (_, e) =>
            {
                var point = e.GetCurrentPoint(viewer);
                if (!point.Properties.IsLeftButtonPressed || !source.CapturePointer(e.Pointer)) return;
                start = point.Position;
                pointer = e.Pointer.PointerId;
                x = viewer.HorizontalOffset;
                y = viewer.VerticalOffset;
                e.Handled = true;
            };
            source.PointerMoved += (_, e) =>
            {
                if (pointer != e.Pointer.PointerId) return;
                var p = e.GetCurrentPoint(viewer).Position;
                viewer.ChangeView(x + start.X - p.X, y + start.Y - p.Y, null, true);
            };
            source.PointerReleased += (_, e) =>
            {
                if (pointer == e.Pointer.PointerId) source.ReleasePointerCapture(e.Pointer);
            };
            source.PointerCaptureLost += (_, _) => pointer = null;
            source.PointerWheelChanged += (_, e) =>
            {
                var p = e.GetCurrentPoint(viewer);
                float zoom = Math.Clamp(viewer.ZoomFactor * (p.Properties.MouseWheelDelta > 0 ? 1.25f : .8f), 1, 16);
                double scale = zoom / viewer.ZoomFactor;
                viewer.ChangeView((viewer.HorizontalOffset + p.Position.X) * scale - p.Position.X,
                    (viewer.VerticalOffset + p.Position.Y) * scale - p.Position.Y, zoom, true);
                e.Handled = true;
            };
        }

        private void FitSource()
        {
            if (sourceWidth == 0 || viewer.ActualWidth <= 1 || viewer.ActualHeight <= 1) return;
            double scale = Math.Min((viewer.ActualWidth - 1) / sourceWidth, (viewer.ActualHeight - 1) / sourceHeight);
            preview.Width = Math.Max(1, sourceWidth * scale);
            preview.Height = Math.Max(1, sourceHeight * scale);
            if (currentBand >= 0) ShowBand(currentBand);
        }

        private void ResetTable()
        {
            sourceWidth = sourceHeight = firstRow = firstColumn = 0;
            gridPager.Children.Clear();
            gridPager.Visibility = Visibility.Collapsed;
            bands = [];
            HideBand();
        }

        private void HideBand()
        {
            currentBand = -1;
            sourceNote.Text = Math.Max(sourceWidth, sourceHeight) > 2400 ? "Reduced preview" : "In-memory preview";
            highlight.Visibility = Visibility.Collapsed;
        }

        private void ShowBand(int row)
        {
            if (row < 0 || row >= bands.Length || editor?.Text != rendered) { HideBand(); return; }
            currentBand = row;
            if (compare.IsChecked != true)
            {
                compare.IsChecked = true;
                ShowSource();
            }
            if (!(preview.Width > 0) || !(preview.Height > 0)) return;
            var band = bands[row];
            double sx = preview.Width / sourceWidth, sy = preview.Height / sourceHeight;
            double left = sx * band[0], top = sy * band[1];
            highlight.Margin = new Thickness(left, top, 0, 0);
            highlight.Width = Math.Max(1, (band[2] - band[0]) * sx);
            highlight.Height = Math.Max(1, (band[3] - band[1]) * sy);
            highlight.Visibility = Visibility.Visible;
            sourceNote.Text = $"OCR row {row + 1}";
            double center = (top + highlight.Height / 2) * viewer.ZoomFactor;
            viewer.ChangeView(null, Math.Max(0, center - viewer.ViewportHeight / 2), null, true);
        }

        private void EditCell(int row, int start, int length)
        {
            if (editor == null) return;
            grid.IsChecked = false;
            SetMode();
            if (compare.IsChecked == true) ShowBand(row);
            editor.Focus(FocusState.Programmatic);
            editor.Select(start, length);
        }

        private void FitTable()
        {
            if (cells.Content is not Grid table) return;
            int count = table.ColumnDefinitions.Count - 1;
            table.Width = Math.Max(cells.ActualWidth - 12, 52 + count * 118);
        }

        private void DrawTable()
        {
            const int rowPage = 24, columnPage = 8;
            if (editor == null || editor.Text.Length == 0)
            {
                cells.Content = RustyUi.Empty("\uE80A", "No cells to display", "Turn off Grid view to enter tab-separated values.");
                return;
            }
            // Keep native selection offsets; WinUI can normalize CRLF on assignment.
            string text = editor.Text;
            var lines = new List<(int Start, int Length)>();
            int start = 0, fields = 1, columns = 1;
            for (int i = 0; i <= text.Length; i++)
            {
                if (i < text.Length && text[i] == '\t') fields++;
                if (i < text.Length && text[i] is not ('\r' or '\n')) continue;
                lines.Add((start, i - start));
                columns = Math.Max(columns, fields);
                fields = 1;
                if (i + 1 < text.Length && text[i] == '\r' && text[i + 1] == '\n') i++;
                start = i + 1;
            }
            firstRow = Math.Min(firstRow, (lines.Count - 1) / rowPage * rowPage);
            firstColumn = Math.Min(firstColumn, (columns - 1) / columnPage * columnPage);
            int endRow = Math.Min(lines.Count, firstRow + rowPage);
            int endColumn = Math.Min(columns, firstColumn + columnPage);
            gridPager.Children.Clear();
            gridPager.Visibility = Visibility.Visible;
            Button Step(string glyph, string name, bool enabled, int rows, int cols)
            {
                var step = IconButton(glyph, name);
                step.IsEnabled = enabled;
                step.Click += (_, _) =>
                {
                    firstRow += rows;
                    firstColumn += cols;
                    DrawTable();
                };
                return step;
            }
            if (lines.Count > rowPage || columns > columnPage)
            {
                var moveRows = RustyUi.Toolbar(Step("\uE74A", "Previous rows", firstRow > 0, -rowPage, 0),
                    Step("\uE74B", "Next rows", endRow < lines.Count, rowPage, 0));
                var moveColumns = RustyUi.Toolbar(Step("\uE72B", "Previous columns", firstColumn > 0, 0, -columnPage),
                    Step("\uE72A", "Next columns", endColumn < columns, 0, columnPage));
                moveRows.Visibility = ShowIf(lines.Count > rowPage);
                moveColumns.Visibility = ShowIf(columns > columnPage);
                var range = Note($"Rows {firstRow + 1}–{endRow} of {lines.Count}  ·  Columns {firstColumn + 1}–{endColumn} of {columns}");
                range.VerticalAlignment = VerticalAlignment.Center;
                range.TextAlignment = TextAlignment.Center;
                gridPager.Children.Add(Row(moveRows, range, moveColumns));
            }
            else gridPager.Children.Add(Caption($"{lines.Count} rows · {columns} columns"));

            var body = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            void Place(FrameworkElement control, int row, int column)
            {
                Grid.SetRow(control, row);
                Grid.SetColumn(control, column);
                body.Children.Add(control);
            }
            Place(RustyUi.Cell("Row", true, true), 0, 0);
            for (int c = firstColumn; c < endColumn; c++)
            {
                body.ColumnDefinitions.Add(new ColumnDefinition());
                var heading = RustyUi.Inset(Caption($"Column {c + 1}"));
                heading.Padding = new Thickness(8, 4, 8, 4);
                Place(heading, 0, c - firstColumn + 1);
            }
            bool originalRows = editor.Text == rendered && bands.Length == lines.Count;
            if (!originalRows) hint.Text = "Select a cell to edit the TSV. Edited rows are no longer linked to their original locations. Check formulas before pasting.";
            for (int r = firstRow; r < endRow; r++)
            {
                int rowIndex = r;
                int displayRow = r - firstRow + 1;
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var number = new Button { Content = RustyUi.Cell((r + 1).ToString(), true), IsEnabled = originalRows,
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Style = StyleFor("SubtleButtonStyle"), Padding = new Thickness(4) };
                AutomationProperties.SetName(number, $"Compare source row {r + 1}");
                ToolTipService.SetToolTip(number, $"Show row {r + 1} in the source");
                number.Click += (_, _) => ShowBand(rowIndex);
                Place(number, displayRow, 0);
                var line = lines[r];
                int at = line.Start, end = line.Start + line.Length;
                for (int c = 0; c < endColumn && at <= end; c++)
                {
                    int split = text.IndexOf('\t', at, end - at);
                    int to = split < 0 ? end : split;
                    if (c >= firstColumn)
                    {
                        int offset = at, length = to - at;
                        string value = text.Substring(offset, length);
                        var cell = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 5, 8, 5),
                            HorizontalContentAlignment = HorizontalAlignment.Stretch,
                            Content = RustyUi.Cell(value, numeric: decimal.TryParse(value, out _)) };
                        AutomationProperties.SetName(cell, $"Edit row {r + 1}, column {c + 1}: {value}");
                        ToolTipService.SetToolTip(cell, value.Length == 0 ? "Empty cell" : value);
                        cell.Click += (_, _) => EditCell(rowIndex, offset, length);
                        Place(cell, displayRow, c - firstColumn + 1);
                    }
                    at = to + 1;
                }
            }
            cells.Content = body;
            FitTable();
            cells.ChangeView(0, 0, null, true);
        }
    }
}
