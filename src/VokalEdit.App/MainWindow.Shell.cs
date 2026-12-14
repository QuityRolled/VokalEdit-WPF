using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rectangle = System.Windows.Shapes.Rectangle;
using VokalEdit.Core.Model;
using VokalEdit.Core.Synth;

namespace VokalEdit.App;

/// <summary>
/// The Synthesizer V Studio 2 style shell: track rows, note inspector fields,
/// right dock tabs, bottom lanes and the saved layout. All editing and
/// playback still go through the handlers in MainWindow.xaml.cs.
/// </summary>
public partial class MainWindow
{
    private sealed class ShellLayout
    {
        public double LeftWidth { get; set; } = 232;
        public double RightWidth { get; set; } = 252;
        public bool RightCollapsed { get; set; }
        public double LaneHeight { get; set; } = 96;
        public int SnapIndex { get; set; } = 2;
        public bool Loop { get; set; }
        public bool Metronome { get; set; }
        public double WindowWidth { get; set; }
        public double WindowHeight { get; set; }
        public Dictionary<string, double> Sliders { get; set; } = new();
    }

    private static readonly string LayoutPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VokalEdit", "ui-layout.json");

    private static readonly Brush RowSelected = new SolidColorBrush(Color.FromRgb(0x2A, 0x35, 0x40));
    private static readonly Brush RowNormal = Brushes.Transparent;
    private static readonly Brush RowHover = new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x2E));

    private ShellLayout _layout = new();
    private double _rightWidth = 252;
    private bool _shellReady;

    /// <summary>Called from Loaded; applies the saved layout and starts the shell sync.</summary>
    public void Shell_Loaded(object sender, RoutedEventArgs e)
    {
        _layout = LoadLayout();
        _rightWidth = _layout.RightWidth > 120 ? _layout.RightWidth : 252;

        LeftColumn.Width = new GridLength(Math.Clamp(_layout.LeftWidth, 150, 480));
        ApplyDockState();
        LaneRow.Height = new GridLength(Math.Clamp(_layout.LaneHeight, 30, 320));

        if (_layout.WindowWidth >= MinWidth && _layout.WindowHeight >= MinHeight)
        {
            Width = _layout.WindowWidth;
            Height = _layout.WindowHeight;
        }

        SnapCombo.SelectedIndex = Math.Clamp(_layout.SnapIndex, 0, Math.Max(0, SnapCombo.Items.Count - 1));
        LoopToggle.IsChecked = _layout.Loop;
        MetronomeToggle.IsChecked = _layout.Metronome;
        ApplySliders();
        PopulateVoiceTab();

        Roll.ViewportChanged += (_, _) => SyncLanes();
        Roll.SelectionChanged += (_, note) => ShellShowNote(note);
        Roll.Edited += (_, _) =>
        {
            ShellRefreshTracks();
            ShellShowNote(Roll.SelectedNote);
        };

        Lanes.Bind(TrackKey());
        _shellReady = true;

        DependencyPropertyDescriptor
            .FromProperty(TitleProperty, typeof(Window))
            ?.AddValueChanged(this, (_, _) => ShellRefreshTracks());

        Closing += (_, _) => SaveLayout();
        SizeChanged += (_, _) => SyncLanes();

        ShellRefreshTracks();
        ShellShowNote(Roll.SelectedNote);
        SyncLanes();
    }

    private void ApplyDockState()
    {
        RightColumn.Width = new GridLength(_layout.RightCollapsed ? 0 : _rightWidth);
        RightDock.Visibility = _layout.RightCollapsed ? Visibility.Collapsed : Visibility.Visible;
        CollapseDockButton.Content = _layout.RightCollapsed ? "\u25C2" : "\u25B8";
        CollapseDockButton.ToolTip = _layout.RightCollapsed ? "Show the right dock" : "Hide the right dock";
    }

    private void CollapseDock_Click(object sender, RoutedEventArgs e)
    {
        if (!_layout.RightCollapsed && RightColumn.ActualWidth > 120)
        {
            _rightWidth = RightColumn.ActualWidth;
        }

        _layout.RightCollapsed = !_layout.RightCollapsed;
        ApplyDockState();
        SyncLanes();
    }

    // ---- Track rows -------------------------------------------------------

    private string TrackKey()
    {
        int index = _track is null ? 0 : _project.Song.Tracks.IndexOf(_track);
        return "track-" + Math.Max(0, index);
    }

    private void ShellRefreshTracks()
    {
        if (!_shellReady)
        {
            return;
        }

        TrackRows.Children.Clear();
        int index = 0;
        foreach (var track in _project.Song.Tracks)
        {
            bool selected = ReferenceEquals(track, _track);
            string voice = string.IsNullOrWhiteSpace(track.Singer)
                ? (track.IsInstrumental ? "No voice" : "Voice " + (index + 1))
                : track.Singer!;

            var row = new Border
            {
                Background = selected ? RowSelected : RowNormal,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = track
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var swatch = new Rectangle
            {
                Fill = BrushFromColor(track.Color, selected ? 0x4C : 0x77, selected ? 0xC2 : 0xB0, selected ? 0xFF : 0xF0),
                RadiusX = 1.5,
                RadiusY = 1.5,
                Margin = new Thickness(0, 3, 0, 3)
            };
            grid.Children.Add(swatch);

            var texts = new StackPanel { Margin = new Thickness(7, 4, 4, 4) };
            texts.Children.Add(new TextBlock
            {
                Text = track.Name,
                FontSize = 12,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6)),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            texts.Children.Add(new TextBlock
            {
                Text = voice,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            var count = new TextBlock
            {
                Text = track.Notes.Count.ToString(),
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x6E, 0x6E, 0x6E)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 8, 0)
            };
            Grid.SetColumn(count, 2);
            grid.Children.Add(count);

            row.Child = grid;
            row.MouseEnter += (_, _) =>
            {
                if (!ReferenceEquals(track, _track)) row.Background = RowHover;
            };
            row.MouseLeave += (_, _) => row.Background = ReferenceEquals(track, _track) ? RowSelected : RowNormal;
            row.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                SelectTrack(track);
                Lanes.Bind(TrackKey());
                SyncLanes();
                ShellRefreshTracks();
            };

            TrackRows.Children.Add(row);
            index++;
        }

        // The old list stays hidden; the new rows are the visible track list.
        TrackList.Visibility = Visibility.Collapsed;

        TempoBox.Text = _project.Song.TempoBpm.ToString("0.##");
        int beats = Math.Max(1, _project.Song.TimeSignatures.Count > 0
            ? _project.Song.TimeSignatures[0].Numerator
            : (int)_project.Song.BeatsPerMeasure);
        int unit = _project.Song.TimeSignatures.Count > 0 ? _project.Song.TimeSignatures[0].Denominator : 4;
        SigBox.Text = $"{beats}/{unit}";
    }

    private static Brush BrushFromColor(string? color, int r, int g, int b)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(color) &&
                ColorConverter.ConvertFromString(color) is Color parsed)
            {
                // Keep the track's own hue, scaled for the dim or bright state.
                double scale = r / 200.0;
                return new SolidColorBrush(Color.FromRgb(
                    (byte)Math.Clamp(parsed.R * scale, 0, 255),
                    (byte)Math.Clamp(parsed.G * scale, 0, 255),
                    (byte)Math.Clamp(parsed.B * scale, 0, 255)));
            }
        }
        catch (FormatException)
        {
            // Fall through to the default accent.
        }

        return new SolidColorBrush(Color.FromRgb((byte)r, (byte)g, (byte)b));
    }

    // ---- Note inspector ---------------------------------------------------

    private void ShellShowNote(Note? note)
    {
        if (!_shellReady)
        {
            return;
        }

        _updatingPanels = true;
        try
        {
            if (note is null)
            {
                PitchBox.Text = string.Empty;
                StartBox.Text = string.Empty;
                LengthBox.Text = string.Empty;
                PhonemeBox.Text = string.Empty;
                return;
            }

            PitchBox.Text = $"{PitchNames.Name(note.Pitch)}  ({note.Pitch})";
            StartBox.Text = DescribePosition(note.Start);
            LengthBox.Text = $"{note.Duration / TempoMap.BlicksPerQuarter:0.##} beats";
            PhonemeBox.Text = "auto";
        }
        finally
        {
            _updatingPanels = false;
        }
    }

    // ---- Bottom lanes -----------------------------------------------------

    private void SyncLanes()
    {
        if (!_shellReady)
        {
            return;
        }

        Lanes.PixelsPerQuarter = Roll.PixelsPerQuarter;
        Lanes.OffsetX = Roll.OffsetX;
        Lanes.Bpm = _project.Song.TempoBpm;
        Lanes.InvalidateVisual();
    }

    // ---- Right dock -------------------------------------------------------

    private void PopulateVoiceTab()
    {
        try
        {
            var settings = new SynthSettingsStore().Load();
            BankCombo.Items.Clear();
            foreach (string bank in settings.VoiceBanks)
            {
                string name = Path.GetFileName(bank.TrimEnd('\\', '/'));
                BankCombo.Items.Add(string.IsNullOrWhiteSpace(name) ? bank : name);
            }

            if (BankCombo.Items.Count > 0)
            {
                string active = settings.ActiveVoiceBank() ?? string.Empty;
                string activeName = Path.GetFileName(active.TrimEnd('\\', '/'));
                int index = BankCombo.Items.IndexOf(activeName);
                BankCombo.SelectedIndex = index >= 0 ? index : 0;
            }

            PhonemeInfoText.Text = PhonemeLocator.Describe(settings.PhonemeDataFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BankCombo.Items.Clear();
        }
    }

    private void VocalMode_Click(object sender, RoutedEventArgs e)
    {
        bool sing = ReferenceEquals(sender, SingToggle);
        SingToggle.IsChecked = sing;
        RapToggle.IsChecked = !sing;
    }

    private void SnapCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // The roll snap stays at 1/16 for now; the choice is remembered.
    }

    // ---- Layout persistence -----------------------------------------------

    private static ShellLayout LoadLayout()
    {
        try
        {
            if (File.Exists(LayoutPath))
            {
                var loaded = JsonSerializer.Deserialize<ShellLayout>(File.ReadAllText(LayoutPath));
                if (loaded is not null)
                {
                    loaded.Sliders ??= new Dictionary<string, double>();
                    return loaded;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken layout file falls back to the defaults.
        }

        return new ShellLayout();
    }

    private void ApplySliders()
    {
        foreach (var slider in new[] { LoudSlider, TensionSlider, BreathSlider, GenderSlider, ToneSlider,
                     ReverbMixSlider, ReverbRoomSlider, ReverbDecaySlider, EqLowSlider, EqMidSlider, EqHighSlider })
        {
            if (slider.Tag is string key && _layout.Sliders.TryGetValue(key, out double value))
            {
                slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
            }
            else if (slider.Name != null && _layout.Sliders.TryGetValue(slider.Name, out double saved))
            {
                slider.Value = Math.Clamp(saved, slider.Minimum, slider.Maximum);
            }
        }
    }

    private void SaveLayout()
    {
        if (!_shellReady)
        {
            return;
        }

        if (WindowState == WindowState.Normal)
        {
            _layout.WindowWidth = Width;
            _layout.WindowHeight = Height;
        }

        if (LeftColumn.ActualWidth >= 150)
        {
            _layout.LeftWidth = LeftColumn.ActualWidth;
        }

        if (!_layout.RightCollapsed && RightColumn.ActualWidth > 120)
        {
            _layout.RightWidth = RightColumn.ActualWidth;
        }
        else
        {
            _layout.RightWidth = _rightWidth;
        }

        if (LaneRow.ActualHeight >= 30)
        {
            _layout.LaneHeight = LaneRow.ActualHeight;
        }

        _layout.SnapIndex = SnapCombo.SelectedIndex;
        _layout.Loop = LoopToggle.IsChecked == true;
        _layout.Metronome = MetronomeToggle.IsChecked == true;

        foreach (var slider in new[] { LoudSlider, TensionSlider, BreathSlider, GenderSlider, ToneSlider,
                     ReverbMixSlider, ReverbRoomSlider, ReverbDecaySlider, EqLowSlider, EqMidSlider, EqHighSlider })
        {
            string key = slider.Tag as string ?? slider.Name;
            _layout.Sliders[key] = slider.Value;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LayoutPath)!);
            File.WriteAllText(LayoutPath,
                JsonSerializer.Serialize(_layout, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Losing the layout is not worth a dialog.
        }
    }
}
