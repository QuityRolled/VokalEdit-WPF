using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VokalEdit.App.Services;
using VokalEdit.Core.Audio;
using VokalEdit.Core.Model;
using VokalEdit.Core.Synth;

namespace VokalEdit.App;

public enum AudioApplyMode
{
    None,
    NewProject,
    CurrentProject
}

public partial class AudioToNotesWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly TempoMap _tempo;
    private readonly PresetStore _presetStore = new();
    private readonly AudioPlayer _audio = new();
    private readonly PulseSynth _synth = new();
    private readonly Dictionary<string, AudioToNotesOptions> _customPresets = new();
    private CancellationTokenSource? _cancellation;
    private bool _updatingPreset;
    private Song? _previewSong;

    public AudioToNotesWindow(TempoMap tempo)
    {
        InitializeComponent();
        _tempo = tempo;

        foreach (var name in AudioPresetCatalog.Names)
        {
            PresetCombo.Items.Add(name);
        }

        foreach (var preset in _presetStore.LoadCustom())
        {
            _customPresets[preset.Name] = preset.Options;
            PresetCombo.Items.Add(preset.Name);
        }

        QuantizeCombo.Items.Add("Off");
        QuantizeCombo.Items.Add("1/4");
        QuantizeCombo.Items.Add("1/8");
        QuantizeCombo.Items.Add("1/16");
        QuantizeCombo.Items.Add("Triplet 1/8");
        CreditsText.Text = ModelFiles.CreditsText;
        ModelStatusText.Text = BuildModelStatus();
        RefreshModelDownloadButton();

        PresetCombo.SelectedItem = AudioPresetCatalog.CleanVocal;
        ApplyOptions(AudioPresetCatalog.Create(AudioPresetCatalog.CleanVocal));
        Closed += (_, _) =>
        {
            _cancellation?.Cancel();
            _audio.Dispose();
        };
    }

    public AudioApplyMode ApplyMode { get; private set; }
    public Song? PreviewSong => _previewSong;

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingPreset || PresetCombo.SelectedItem is not string name)
        {
            return;
        }

        if (_customPresets.TryGetValue(name, out var custom))
        {
            ApplyOptions(custom.Clone());
        }
        else if (name == AudioPresetCatalog.Custom)
        {
            // Keep the current values; the user can edit every field.
        }
        else if (AudioPresetCatalog.Names.Contains(name))
        {
            ApplyOptions(AudioPresetCatalog.Create(name));
        }
    }

    private void ApplyOptions(AudioToNotesOptions options)
    {
        PitchConfidenceBox.Text = F(options.PitchConfidenceThreshold);
        NoteConfidenceBox.Text = F(options.NoteConfidenceThreshold);
        MinLengthBox.Text = F(options.MinimumNoteLengthMs);
        MinGapBox.Text = F(options.MinimumGapMs);
        LowPitchBox.Text = options.LowestPitch.ToString(CultureInfo.InvariantCulture);
        HighPitchBox.Text = options.HighestPitch.ToString(CultureInfo.InvariantCulture);
        SnapCheck.IsChecked = options.SnapToSemitones;
        VibratoBox.Text = F(options.VibratoSmoothing);
        SilenceBox.Text = F(options.SilenceGateDb);
        QuantizeCombo.SelectedIndex = (int)options.Quantize;
        CurveSmoothingBox.Text = F(options.PitchCurveSmoothing);
    }

    private AudioToNotesOptions ReadOptions()
    {
        var options = new AudioToNotesOptions
        {
            PitchConfidenceThreshold = ReadDouble(PitchConfidenceBox, "Pitch confidence"),
            NoteConfidenceThreshold = ReadDouble(NoteConfidenceBox, "Note confidence"),
            MinimumNoteLengthMs = ReadDouble(MinLengthBox, "Minimum note length"),
            MinimumGapMs = ReadDouble(MinGapBox, "Minimum gap"),
            LowestPitch = ReadInt(LowPitchBox, "Lowest note"),
            HighestPitch = ReadInt(HighPitchBox, "Highest note"),
            SnapToSemitones = SnapCheck.IsChecked == true,
            VibratoSmoothing = ReadDouble(VibratoBox, "Vibrato smoothing"),
            SilenceGateDb = ReadDouble(SilenceBox, "Silence gate"),
            Quantize = (QuantizeGrid)Math.Max(0, QuantizeCombo.SelectedIndex),
            PitchCurveSmoothing = ReadDouble(CurveSmoothingBox, "Pitch curve smoothing")
        };
        options.Validate();
        if (options.HighestPitch < options.LowestPitch)
        {
            throw new InvalidOperationException("The highest note must be above the lowest note.");
        }

        return options;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose audio for note detection",
            Filter = "Audio (*.wav;*.mp3;*.flac;*.ogg)|*.wav;*.mp3;*.flac;*.ogg|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            AudioPathBox.Text = dialog.FileName;
            StatusText.Text = "Audio file selected. Press Analyze.";
        }
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(AudioPathBox.Text) || !File.Exists(AudioPathBox.Text))
        {
            ShowError("Choose an audio file first.");
            return;
        }

        AudioToNotesOptions options;
        try
        {
            options = ReadOptions();
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            ShowError(ex.Message);
            return;
        }

        _cancellation?.Cancel();
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        _previewSong = null;
        PreviewButton.IsEnabled = false;
        ApplyNewButton.IsEnabled = false;
        ApplyCurrentButton.IsEnabled = false;
        SetBusy(true);
        AnalysisProgress.Value = 0;
        StatusText.Text = "Loading audio…";
        DownloadButton.Visibility = Visibility.Collapsed;

        try
        {
            var progress = new Progress<double>(value =>
            {
                AnalysisProgress.Value = Math.Clamp(value, 0, 1);
            });

            var audio = await Task.Run(() => AudioFileLoader.Load(AudioPathBox.Text), token);
            StatusText.Text = "Tracking pitch and notes…";
            var analyzer = new AudioToNotesAnalyzer();
            var result = await analyzer.AnalyzeAsync(
                audio, options, SelectedDevice(), _tempo, progress, token);

            _previewSong = result.CreateSong("Audio to Notes");
            PreviewRoll.SetSong(_previewSong, _previewSong.Tracks.FirstOrDefault(), resetView: true);
            PreviewRoll.SetExternalPitchCurve(BuildPitchCurve(result));
            PreviewHint.Text =
                $"{result.Notes.Count} notes, {result.PitchCurve.Frames.Count} pitch frames. " +
                "Drag or delete notes in this preview, then apply.";
            StatusText.Text = $"Ready. {result.Notes.Count} notes detected. Preview is not committed yet.";
            PreviewButton.IsEnabled = result.Notes.Count > 0;
            ApplyNewButton.IsEnabled = result.Notes.Count > 0;
            ApplyCurrentButton.IsEnabled = result.Notes.Count > 0;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Analysis cancelled.";
        }
        catch (ModelMissingException ex)
        {
            StatusText.Text = $"{ex.Model.DisplayName} is missing.";
            DownloadButton.Tag = ex.Model;
            DownloadButton.Content = $"Download {ex.Model.DisplayName} ({ex.Model.SizeText})";
            DownloadButton.Visibility = Visibility.Visible;
            ShowError(
                $"{ex.Model.DisplayName} is missing.\n\n" +
                $"Expected file:\n{ex.FileName}\n\n" +
                $"Download size: {ex.Model.SizeText}\n\n" +
                "Use the Download button in this window. The feature runs locally after the download.");
        }
        catch (Exception ex)
        {
            StatusText.Text = "Analysis failed.";
            ShowError("Could not analyze this audio.\n\n" + ex.Message);
        }
        finally
        {
            _cancellation = null;
            SetBusy(false);
        }
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (DownloadButton.Tag is not ModelFile model)
        {
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"Download {model.DisplayName}?\n\nSize: {model.SizeText}\n" +
            "The file is saved in the models folder next to VokalEdit. " +
            "No network is used during analysis after the download.",
            "Download model",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        DownloadButton.IsEnabled = false;
        AnalysisProgress.Value = 0;
        StatusText.Text = $"Downloading {model.DisplayName} ({model.SizeText})…";
        try
        {
            var progress = new Progress<double>(value => AnalysisProgress.Value = Math.Clamp(value, 0, 1));
            await ModelDownloader.DownloadAsync(
                model, ModelFiles.PathFor(model), progress);
            StatusText.Text = $"{model.DisplayName} downloaded.";
            ModelStatusText.Text = BuildModelStatus();
            RefreshModelDownloadButton();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Download failed.";
            ShowError("Could not download the model.\n\n" + ex.Message);
        }
        finally
        {
            DownloadButton.IsEnabled = true;
        }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (_audio.IsPlaying)
        {
            _audio.Stop();
            PreviewButton.Content = "\u25B6  Preview sound";
            return;
        }

        if (_previewSong is null)
        {
            return;
        }

        try
        {
            var rendered = await Task.Run(() => _synth.Render(_previewSong));
            _audio.Play(rendered, 0.7);
            PreviewButton.Content = "\u25A0  Stop preview";
        }
        catch (Exception ex)
        {
            ShowError("Could not play the preview.\n\n" + ex.Message);
        }
    }

    private void ApplyNew_Click(object sender, RoutedEventArgs e)
    {
        if (_previewSong is null)
        {
            return;
        }

        ApplyMode = AudioApplyMode.NewProject;
        DialogResult = true;
        Close();
    }

    private void ApplyCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (_previewSong is null)
        {
            return;
        }

        ApplyMode = AudioApplyMode.CurrentProject;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null && !_cancellation.IsCancellationRequested)
        {
            _cancellation.Cancel();
            StatusText.Text = "Cancelling…";
            return;
        }

        _audio.Stop();
        DialogResult = false;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
        _audio.Stop();
        DialogResult = false;
        Close();
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        AudioToNotesOptions options;
        try
        {
            options = ReadOptions();
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            ShowError(ex.Message);
            return;
        }

        string? name = PromptForName();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            _presetStore.SaveCustom(name, options);
            _customPresets[name.Trim()] = options.Clone();
            if (!PresetCombo.Items.Contains(name.Trim()))
            {
                PresetCombo.Items.Add(name.Trim());
            }

            _updatingPreset = true;
            PresetCombo.SelectedItem = name.Trim();
            _updatingPreset = false;
            StatusText.Text = $"Preset “{name.Trim()}” saved.";
        }
        catch (Exception ex)
        {
            ShowError("Could not save the preset.\n\n" + ex.Message);
        }
    }

    private void SetBusy(bool busy)
    {
        AnalyzeButton.IsEnabled = !busy;
        PresetCombo.IsEnabled = !busy;
        DeviceCombo.IsEnabled = !busy;
    }

    private OnnxDevice SelectedDevice() => DeviceCombo.SelectedIndex switch
    {
        1 => OnnxDevice.Gpu,
        2 => OnnxDevice.Cpu,
        _ => OnnxDevice.Auto
    };

    private PitchCurve? BuildPitchCurve(AudioToNotesResult result)
    {
        var points = result.PitchCurve.Frames
            .Where(f => f.Confidence > 0)
            .Select(f => new CurvePoint(
                (long)_tempo.SecondsToBlicks(f.TimeSeconds),
                f.Cents / 100.0))
            .ToArray();
        return points.Length == 0 ? null : new PitchCurve(points);
    }

    private string BuildModelStatus()
    {
        var lines = new List<string>();
        foreach (var model in ModelFiles.All)
        {
            string path = ModelFiles.PathFor(model);
            lines.Add(File.Exists(path)
                ? $"{model.DisplayName}: ready ({model.SizeText})"
                : $"{model.DisplayName}: missing ({model.SizeText})");
        }

        return string.Join("\n", lines);
    }

    private void RefreshModelDownloadButton()
    {
        var missing = ModelFiles.All.FirstOrDefault(model => !File.Exists(ModelFiles.PathFor(model)));
        if (missing is null)
        {
            DownloadButton.Visibility = Visibility.Collapsed;
            return;
        }

        DownloadButton.Tag = missing;
        DownloadButton.Content = $"Download {missing.DisplayName} ({missing.SizeText})";
        DownloadButton.Visibility = Visibility.Visible;
    }

    private string? PromptForName()
    {
        var window = new Window
        {
            Title = "Save preset",
            Width = 360,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Preset name", Margin = new Thickness(0, 0, 0, 6) });
        var box = new TextBox { Text = "My preset", Padding = new Thickness(7, 4, 7, 4) };
        panel.Children.Add(box);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var ok = new Button { Content = "Save", Padding = new Thickness(12, 5, 12, 5), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0) };
        ok.Click += (_, _) => window.DialogResult = true;
        cancel.Click += (_, _) => window.DialogResult = false;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        window.Content = panel;

        return window.ShowDialog() == true ? box.Text.Trim() : null;
    }

    private void ShowError(string message) =>
        MessageBox.Show(this, message, "Audio to Notes", MessageBoxButton.OK, MessageBoxImage.Warning);

    private static string F(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);

    private static double ReadDouble(TextBox box, string label)
    {
        if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) &&
            !double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            throw new FormatException($"{label} must be a number.");
        }

        return value;
    }

    private static int ReadInt(TextBox box, string label)
    {
        if (!int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int value) &&
            !int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            throw new FormatException($"{label} must be a whole number.");
        }

        return value;
    }
}
