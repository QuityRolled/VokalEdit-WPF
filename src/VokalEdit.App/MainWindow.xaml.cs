using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using VokalEdit.App.Controls;
using VokalEdit.App.Services;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;
using VokalEdit.Core.Synth;
using Wpf.Ui.Appearance;

namespace VokalEdit.App;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly AudioPlayer _audio = new();
    private readonly DispatcherTimer _timer;
    private readonly PulseSynth _synth = new();
    private readonly SynthRenderService _renderer = new();

    private IEditorProject _project;
    private SongTrack? _track;
    private Note? _selected;
    private Note? _lyricBoxNote;
    private Note? _lyricTarget;
    private RenderedAudio? _rendered;
    private bool _dirty;
    private bool _syncingScroll;
    private bool _updatingPanels;

    public MainWindow()
    {
        InitializeComponent();

        _project = ProjectFileIO.CreateEmpty();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _timer.Tick += (_, _) => OnPlaybackTick();

        Roll.SelectionChanged += Roll_SelectionChanged;
        Roll.Edited += Roll_Edited;
        Roll.DeleteRequested += (_, _) => DeleteSelectedNote();
        Roll.LyricEditRequested += Roll_LyricEditRequested;
        Roll.AddNoteRequested += Roll_AddNoteRequested;
        Roll.ViewportChanged += (_, _) => SyncScrollbars();

        Closed += (_, _) =>
        {
            _timer.Stop();
            _audio.Dispose();
            SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
        };
        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

        Loaded += (_, _) =>
        {
            Roll.SetSong(_project.Song, _track, resetView: true);
            SyncScrollbars();
            Roll.Focus();
        };

        ShowProject(resetView: true);
    }

    public void OpenFile(string path)
    {
        try
        {
            StopPlayback();
            var project = ProjectFileIO.Load(path);
            _project = project;
            _dirty = false;
            ShowProject(resetView: true);
            Roll.SnapToStart();
            SyncScrollbars();
            SetHint($"Opened {project.FileName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "Could not open this project.\n\n" + ex.Message,
                "VokalEdit",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ShowProject(bool resetView)
    {
        _track = _project.Song.Tracks.FirstOrDefault();
        _selected = null;
        RebuildTrackList();
        Roll.SetSong(_project.Song, _track, resetView);
        UpdateSelectedPanel();
        UpdateStatusBar();
        UpdateTitle();
        SyncScrollbars();
    }

    private void RebuildTrackList()
    {
        TrackList.Children.Clear();
        foreach (var track in _project.Song.Tracks)
        {
            bool selected = ReferenceEquals(track, _track);
            string label = track.IsInstrumental ? track.Name + "  (instrumental)" : track.Name;
            var button = new Wpf.Ui.Controls.Button
            {
                Content = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 3),
                Padding = new Thickness(10, 6, 10, 6),
                FontSize = 12,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                ToolTip = $"{track.Notes.Count} notes"
            };
            button.Click += (_, _) => SelectTrack(track);
            TrackList.Children.Add(button);
        }
    }

    private void SelectTrack(SongTrack track)
    {
        if (ReferenceEquals(track, _track))
        {
            return;
        }

        _track = track;
        _selected = null;
        RebuildTrackList();
        Roll.SetTrack(track);
        UpdateSelectedPanel();
        UpdateStatusBar();
        SyncScrollbars();
    }

    private void UpdateTitle()
    {
        Title = _dirty ? $"VokalEdit — {_project.FileName} *" : $"VokalEdit — {_project.FileName}";
    }

    private void UpdateStatusBar()
    {
        FileStatusText.Text = _project.FilePath ?? "New project — not saved yet";

        double bpm = _project.Song.TempoBpm;
        TempoStatusText.Text = _project.Song.Tempo.Points.Count > 1
            ? $"{bpm:0.##} BPM (first tempo)"
            : $"{bpm:0.##} BPM";

        int totalNotes = _project.Song.AllNotes.Count();
        if (_selected is null)
        {
            SelectionStatusText.Text = $"{totalNotes} notes · no selection";
        }
        else
        {
            SelectionStatusText.Text =
                $"{PitchNames.Name(_selected.Pitch)} · \"{_selected.Lyric}\" · {DescribePosition(_selected.Start)}";
        }
    }

    private void UpdateSelectedPanel()
    {
        _updatingPanels = true;
        try
        {
            _lyricBoxNote = _selected;
            if (_selected is null)
            {
                SelectedNoteText.Text = "No note selected";
                LyricBox.Text = string.Empty;
                LyricBox.IsEnabled = false;
            }
            else
            {
                SelectedNoteText.Text =
                    $"{PitchNames.Name(_selected.Pitch)}  ({_selected.Pitch})\n{DescribePosition(_selected.Start)} · {_selected.Duration / TempoMap.BlicksPerQuarter:0.##} beats";
                LyricBox.Text = _selected.Lyric;
                LyricBox.IsEnabled = true;
            }

            NoteCountText.Text = _track is null ? string.Empty : $"{_track.Notes.Count} notes on this track";
        }
        finally
        {
            _updatingPanels = false;
        }
    }

    private string DescribePosition(long blicks)
    {
        long barLength = (long)(TempoMap.BlicksPerQuarter * Math.Max(1, _project.Song.BeatsPerMeasure));
        int bar = barLength > 0 ? (int)(blicks / barLength) + 1 : 1;
        double beatPosition = barLength > 0 ? (blicks % barLength) / TempoMap.BlicksPerQuarter : 0;
        return $"bar {bar}, beat {(int)beatPosition + 1}";
    }

    private void MarkDirty()
    {
        _dirty = true;
        UpdateTitle();
        UpdateStatusBar();
    }

    private void SetHint(string text)
    {
        HintText.Text = text;
    }

    private void SyncScrollbars()
    {
        _syncingScroll = true;
        try
        {
            HorizontalScroll.Maximum = Math.Max(0, Roll.ScrollableWidth);
            HorizontalScroll.ViewportSize = Math.Max(0, Roll.ViewportWidth);
            HorizontalScroll.SmallChange = 40;
            HorizontalScroll.LargeChange = Math.Max(40, Roll.ViewportWidth * 0.9);
            HorizontalScroll.Value = Roll.OffsetX;
            HorizontalScroll.IsEnabled = Roll.ScrollableWidth > 0.5;

            VerticalScroll.Maximum = Math.Max(0, Roll.ScrollableHeight);
            VerticalScroll.ViewportSize = Math.Max(0, Roll.ViewportHeight);
            VerticalScroll.SmallChange = Roll.KeyHeight;
            VerticalScroll.LargeChange = Math.Max(Roll.KeyHeight, Roll.ViewportHeight * 0.9);
            VerticalScroll.Value = Roll.OffsetY;
            VerticalScroll.IsEnabled = Roll.ScrollableHeight > 0.5;
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private void HorizontalScroll_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingScroll)
        {
            return;
        }

        Roll.SetOffsets(e.NewValue, Roll.OffsetY);
    }

    private void VerticalScroll_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingScroll)
        {
            return;
        }

        Roll.SetOffsets(Roll.OffsetX, e.NewValue);
    }

    private void Roll_SelectionChanged(object? sender, Note? note)
    {
        _selected = note;
        UpdateSelectedPanel();
        UpdateStatusBar();
    }

    private void Roll_Edited(object? sender, EventArgs e)
    {
        MarkDirty();
        UpdateSelectedPanel();
        SyncScrollbars();
    }

    private void Roll_AddNoteRequested(object? sender, AddNoteEventArgs e)
    {
        if (_track is null)
        {
            return;
        }

        if (_track.IsInstrumental)
        {
            SetHint("This is an instrumental track. Select a vocal track to add notes.");
            return;
        }

        var note = new Note
        {
            Start = PianoRoll.SnapBlicks(e.Blicks),
            Duration = (long)TempoMap.BlicksPerQuarter,
            Pitch = Math.Clamp(e.Pitch, 0, 127),
            Lyric = "a"
        };

        AddNote(note);
    }

    private void AddNote(Note note)
    {
        if (_track is null || _track.IsInstrumental)
        {
            SetHint("Select a vocal track first.");
            return;
        }

        _track.Notes.Add(note);
        _selected = note;
        Roll.SelectNote(note);
        Roll.RefreshNotes();
        MarkDirty();
        UpdateSelectedPanel();
        SyncScrollbars();
        SetHint("Note added. Double-click it to type a lyric.");
        Roll.Focus();
    }

    private void AddNote_Click(object sender, RoutedEventArgs e)
    {
        if (_track is null)
        {
            return;
        }

        int pitch = _selected?.Pitch ?? 60;
        double blicks = _selected is not null
            ? _selected.End
            : Roll.PlayheadBlicks;

        long start = PianoRoll.SnapBlicks(blicks);
        if (start <= 0 && _track.Notes.Count > 0)
        {
            start = _track.Notes.Max(n => n.End);
        }

        AddNote(new Note
        {
            Start = start,
            Duration = (long)TempoMap.BlicksPerQuarter,
            Pitch = pitch,
            Lyric = "a"
        });
    }

    private void DeleteNote_Click(object sender, RoutedEventArgs e) => DeleteSelectedNote();

    private void DeleteSelectedNote()
    {
        if (_selected is null || _track is null)
        {
            SetHint("Select a note to delete it.");
            return;
        }

        if (!_track.Notes.Remove(_selected))
        {
            return;
        }

        _selected = null;
        Roll.SelectNote(null);
        Roll.RefreshNotes();
        MarkDirty();
        UpdateSelectedPanel();
        SyncScrollbars();
        SetHint("Note deleted.");
        Roll.Focus();
    }

    private void Roll_LyricEditRequested(object? sender, LyricEditEventArgs e)
    {
        _lyricTarget = e.Note;
        LyricEditor.Text = e.Note.Lyric;
        LyricPopup.HorizontalOffset = e.Position.X + 8;
        LyricPopup.VerticalOffset = e.Position.Y - 10;
        LyricPopup.IsOpen = true;
        LyricEditor.Focus();
        LyricEditor.SelectAll();
    }

    private void LyricEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitLyric();
            LyricPopup.IsOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _lyricTarget = null;
            LyricPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void LyricPopup_Closed(object? sender, EventArgs e)
    {
        if (_lyricTarget is not null)
        {
            CommitLyric();
        }
    }

    private void CommitLyric()
    {
        if (_lyricTarget is null)
        {
            return;
        }

        var note = _lyricTarget;
        _lyricTarget = null;
        string text = LyricEditor.Text.Trim();
        note.Lyric = string.IsNullOrEmpty(text) ? "a" : text;
        _selected = note;
        MarkDirty();
        UpdateSelectedPanel();
        Roll.InvalidateVisual();
        Roll.Focus();
    }

    private void LyricBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyLyricFromBox();
            Roll.Focus();
            e.Handled = true;
        }
    }

    private void LyricBox_LostFocus(object sender, RoutedEventArgs e) => ApplyLyricFromBox();

    private void ApplyLyricFromBox()
    {
        if (_updatingPanels || _selected is null || !ReferenceEquals(_selected, _lyricBoxNote))
        {
            return;
        }

        string text = LyricBox.Text.Trim();
        string lyric = string.IsNullOrEmpty(text) ? "a" : text;
        if (lyric == _selected.Lyric)
        {
            return;
        }

        _selected.Lyric = lyric;
        MarkDirty();
        UpdateSelectedPanel();
        Roll.InvalidateVisual();
    }

    private void SynthBanks_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        var window = new SynthBanksWindow(_project.Song) { Owner = this };
        window.ShowDialog();
        SetHint("Ses bankları saved. Playback uses the selected bank.");
        Roll.Focus();
    }

    private void AudioToNotes_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        var dialog = new AudioToNotesWindow(_project.Song.Tempo) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.PreviewSong is null)
        {
            return;
        }

        if (dialog.ApplyMode == AudioApplyMode.NewProject)
        {
            var project = ProjectFileIO.CreateEmpty();
            project.Song.Tracks.Clear();
            project.Song.Tempo = new TempoMap(dialog.PreviewSong.Tempo.Points);
            project.Song.TimeSignatures.Clear();
            project.Song.TimeSignatures.AddRange(dialog.PreviewSong.TimeSignatures);
            foreach (var track in dialog.PreviewSong.Tracks)
            {
                project.Song.Tracks.Add(track);
            }

            _project = project;
            _dirty = true;
            ShowProject(resetView: true);
            SetHint("Audio to Notes created a new project. Save it when you are ready.");
            return;
        }

        SongTrack? added = null;
        foreach (var track in dialog.PreviewSong.Tracks)
        {
            _project.Song.Tracks.Add(track);
            added = track;
        }

        _dirty = true;
        ShowProject(resetView: false);
        if (added is not null)
        {
            SelectTrack(added);
        }

        MarkDirty();
        SetHint("Audio to Notes added a new track. Drag or delete notes to correct it.");
        Roll.Focus();
    }

    private void Open_Click(object sender, RoutedEventArgs e) => OpenFileWithDialog();

    private void Save_Click(object sender, RoutedEventArgs e) => SaveProject();

    private void SaveProject()
    {
        string? path = _project.FilePath;
        if (path is null)
        {
            string extension = _project.FileExtension;
            var dialog = new SaveFileDialog
            {
                Title = "Save the project",
                Filter = extension switch
                {
                    ".vsqx" => "VOCALOID 3/4 project (*.vsqx)|*.vsqx|All files (*.*)|*.*",
                    ".vsq" => "VOCALOID 1/2 project (*.vsq)|*.vsq|All files (*.*)|*.*",
                    ".ust" => "UTAU project (*.ust)|*.ust|All files (*.*)|*.*",
                    ".ustx" => "OpenUtau project (*.ustx)|*.ustx|All files (*.*)|*.*",
                    ".mid" or ".midi" => "MIDI file (*.mid;*.midi)|*.mid;*.midi|All files (*.*)|*.*",
                    ".musicxml" or ".xml" => "MusicXML score (*.musicxml;*.xml)|*.musicxml;*.xml|All files (*.*)|*.*",
                    ".mxl" => "Compressed MusicXML (*.mxl)|*.mxl|All files (*.*)|*.*",
                    ".ufdata" => "UtaFormatix Data (*.ufdata)|*.ufdata|All files (*.*)|*.*",
                    ".vpr" => "VOCALOID 5/6 project (*.vpr)|*.vpr|All files (*.*)|*.*",
                    ".ccs" => "CeVIO project (*.ccs)|*.ccs|All files (*.*)|*.*",
                    ".ccst" => "CeVIO track (*.ccst)|*.ccst|All files (*.*)|*.*",
                    ".tssprj" => "VoiSona project (*.tssprj)|*.tssprj|All files (*.*)|*.*",
                    ".tssln" => "VoiSona solution (*.tssln)|*.tssln|All files (*.*)|*.*",
                    ".tsmsln" => "VoiSona mobile project (*.tsmsln)|*.tsmsln|All files (*.*)|*.*",
                    ".acep" => "ACE Studio project (*.acep)|*.acep|All files (*.*)|*.*",
                    ".acet" => "ACE Studio template (*.acet)|*.acet|All files (*.*)|*.*",
                    ".ppsf" => "Piapro Studio project (*.ppsf)|*.ppsf|All files (*.*)|*.*",
                    ".dv" => "DeepVocal project (*.dv)|*.dv|All files (*.*)|*.*",
                    ".vxf" => "VX-β project (*.vxf)|*.vxf|All files (*.*)|*.*",
                    ".tlp" => "TuneLab project (*.tlp)|*.tlp|All files (*.*)|*.*",
                    ".tlpx" => "TuneLab CBOR project (*.tlpx)|*.tlpx|All files (*.*)|*.*",
                    ".xvsq" => "Cadencii project (*.xvsq)|*.xvsq|All files (*.*)|*.*",
                    ".ds" => "DiffSinger project (*.ds)|*.ds|All files (*.*)|*.*",
                    ".nn" => "NIAONiao project (*.nn)|*.nn|All files (*.*)|*.*",
                    ".aisp" => "AISingers project (*.aisp)|*.aisp|All files (*.*)|*.*",
                    _ => "Synthesizer V project (*.svp)|*.svp|All files (*.*)|*.*"
                },
                FileName = "Untitled" + extension,
                DefaultExt = extension,
                AddExtension = true
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            path = dialog.FileName;
        }

        try
        {
            StopPlayback();
            _project.Save(path);
            _dirty = false;
            UpdateTitle();
            UpdateStatusBar();
            SetHint($"Saved {_project.FileName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "Could not save the project.\n\n" + ex.Message,
                "VokalEdit",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void Play_Click(object sender, RoutedEventArgs e) => _ = TogglePlayAsync();

    private void Stop_Click(object sender, RoutedEventArgs e) => StopPlayback();

    private async Task TogglePlayAsync()
    {
        if (_audio.IsPlaying)
        {
            StopPlayback();
            return;
        }

        if (!_project.Song.AllNotes.Any())
        {
            SetHint("There are no notes to play.");
            return;
        }

        try
        {
            PlayButton.IsEnabled = false;
            SetHint("Rendering the pulse tone…");

            var song = _project.Song;
            var synthSettings = new SynthSettingsStore().Load();
            var playback = await Task.Run(() => _renderer.RenderForPlayback(song, synthSettings));
            _rendered = playback.Audio;

            if (_rendered is null)
            {
                return;
            }

            _audio.Play(_rendered, VolumeSlider.Value);
            Roll.PlayheadBlicks = 0;
            _timer.Start();
            PlayButton.Content = "\u25A0  Stop";
            string warning = string.IsNullOrWhiteSpace(playback.Warning) ? string.Empty : " \u00b7 " + playback.Warning;
            SetHint($"Playing {playback.Engine} \u00b7 {_rendered.DurationSeconds:0.0} s \u00b7 {_project.Song.TempoBpm:0.##} BPM{warning}");
        }
        catch (Exception ex)
        {
            StopPlayback();
            MessageBox.Show(
                this,
                "Could not start playback.\n\n" + ex.Message,
                "VokalEdit",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            PlayButton.IsEnabled = true;
        }
    }

    private void StopPlayback()
    {
        _timer.Stop();
        _audio.Stop();
        _rendered = null;
        PlayButton.Content = "\u25B6  Play";
        Roll.PlayheadBlicks = 0;
        Roll.InvalidateVisual();
    }

    private void OnPlaybackTick()
    {
        if (_rendered is null)
        {
            return;
        }

        double seconds = _audio.PositionSeconds;
        Roll.PlayheadBlicks = _project.Song.Tempo.SecondsToBlicks(Math.Max(0, seconds));
        Roll.EnsurePlayheadVisible();

        if (!_audio.IsPlaying && seconds >= _rendered.DurationSeconds - 0.05)
        {
            StopPlayback();
            SetHint("Playback finished.");
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _audio.SetVolume(e.NewValue);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Roll.Zoom(1);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Roll.Zoom(-1);

    private void ZoomFit_Click(object sender, RoutedEventArgs e)
    {
        double quarters = Math.Max(1, _project.Song.DisplayLengthBlicks / TempoMap.BlicksPerQuarter);
        double width = Math.Max(200, Roll.ViewportWidth - 30);
        Roll.PixelsPerQuarter = width / quarters;
        Roll.SetOffsets(0, Roll.OffsetY);
        Roll.SnapToStart();
        SyncScrollbars();
    }

    private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            ApplicationThemeManager.ApplySystemTheme();
            Roll.InvalidateVisual();
        });
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);

        if (Keyboard.FocusedElement is TextBox)
        {
            return;
        }

        bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        if (control && e.Key == Key.O)
        {
            OpenFileWithDialog();
            e.Handled = true;
        }
        else if (control && e.Key == Key.S)
        {
            SaveProject();
            e.Handled = true;
        }
        else if (e.Key == Key.Space)
        {
            _ = TogglePlayAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            DeleteSelectedNote();
            e.Handled = true;
        }
    }

    private void OpenFileWithDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open a Synthesizer V project",
            Filter = "All supported projects (*.svp;*.vsqx;*.vsq;*.vpr;*.ccs;*.ccst;*.tssprj;*.tssln;*.tsmsln;*.acep;*.acet;*.ppsf;*.dv;*.vxf;*.tlp;*.tlpx;*.xvsq;*.ds;*.nn;*.aisp;*.json;*.ust;*.ustx;*.mid;*.midi;*.musicxml;*.xml;*.mxl;*.ufdata)|*.svp;*.vsqx;*.vsq;*.vpr;*.ccs;*.ccst;*.tssprj;*.tssln;*.tsmsln;*.acep;*.acet;*.ppsf;*.dv;*.vxf;*.tlp;*.tlpx;*.xvsq;*.ds;*.nn;*.aisp;*.json;*.ust;*.ustx;*.mid;*.midi;*.musicxml;*.xml;*.mxl;*.ufdata|Synthesizer V (*.svp;*.json)|*.svp;*.json|VOCALOID (*.vsqx;*.vsq;*.vpr)|*.vsqx;*.vsq;*.vpr|CeVIO (*.ccs;*.ccst)|*.ccs;*.ccst|VoiSona (*.tssprj;*.tssln;*.tsmsln)|*.tssprj;*.tssln;*.tsmsln|ACE Studio (*.acep;*.acet)|*.acep;*.acet|Piapro Studio (*.ppsf)|*.ppsf|DeepVocal (*.dv)|*.dv|VX-β (*.vxf)|*.vxf|TuneLab (*.tlp;*.tlpx)|*.tlp;*.tlpx|Cadencii (*.xvsq)|*.xvsq|DiffSinger (*.ds)|*.ds|NIAONiao (*.nn)|*.nn|AISingers (*.aisp)|*.aisp|UTAU/OpenUtau (*.ust;*.ustx)|*.ust;*.ustx|MIDI (*.mid;*.midi)|*.mid;*.midi|MusicXML (*.musicxml;*.xml;*.mxl)|*.musicxml;*.xml;*.mxl|UtaFormatix (*.ufdata)|*.ufdata|All files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            OpenFile(dialog.FileName);
        }
    }
}
