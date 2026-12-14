using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VokalEdit.Core.Model;
using VokalEdit.Core.Synth;

namespace VokalEdit.App;

/// <summary>
/// The Ses bankları page: shared models, voice banks, phoneme data, thread
/// count, device choice and one Render action.
/// </summary>
public partial class SynthBanksWindow : Window
{
    private readonly Song _song;
    private readonly SynthSettingsStore _store = new();
    private readonly SynthRenderService _renderer = new();
    private SynthSettings _settings;
    private bool _loading;

    public SynthBanksWindow(Song song)
    {
        InitializeComponent();
        _song = song ?? throw new ArgumentNullException(nameof(song));
        _settings = _store.Load();
        LoadSettings();
    }

    private void LoadSettings()
    {
        _loading = true;
        try
        {
            ModelsBox.Text = _settings.ModelsRoot;
            PhonemeBox.Text = _settings.PhonemeDataFolder;
            ThreadsBox.Text = _settings.Threads.ToString();
            DeviceBox.SelectedIndex = 0;

            BankList.Items.Clear();
            foreach (string bank in _settings.VoiceBanks)
            {
                BankList.Items.Add(bank);
            }

            if (_settings.VoiceBanks.Count > 0)
            {
                int index = _settings.VoiceBanks.FindIndex(
                    path => string.Equals(path, _settings.SelectedBank, StringComparison.OrdinalIgnoreCase));
                BankList.SelectedIndex = index >= 0 ? index : 0;
            }
        }
        finally
        {
            _loading = false;
        }

        UpdateModelsStatus();
        UpdatePhonemeStatus();
        UpdateEngineStatus();
        UpdateBankStatus();
    }

    private void Save()
    {
        if (_loading)
        {
            return;
        }

        _settings.Validate();
        try
        {
            _store.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RenderStatusText.Text = "Could not save the settings: " + ex.Message;
        }
    }

    private void UpdateModelsStatus()
    {
        if (string.IsNullOrWhiteSpace(_settings.ModelsRoot) || !Directory.Exists(_settings.ModelsRoot))
        {
            ModelsStatusText.Text = "No models root selected. A render with a voice bank needs one.";
            return;
        }

        var parts = new List<string>();
        foreach (string role in VoiceBankScanner.ModelRoles)
        {
            string folder = Path.Combine(_settings.ModelsRoot, role);
            int count = Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.dnni", SearchOption.TopDirectoryOnly).Count()
                : 0;
            parts.Add($"{role} {count}");
        }

        ModelsStatusText.Text = "Model files found: " + string.Join(" · ", parts);
    }

    private void UpdatePhonemeStatus()
    {
        PhonemeStatusText.Text = VoiceBankScanner.DescribePhonemeData(_settings.PhonemeDataFolder);
    }

    private void UpdateEngineStatus()
    {
        var native = _renderer.Native;
        EngineStatusText.Text = native.IsAvailable
            ? $"Engine: {NativeSynthEngine.LibraryVersion ?? native.Name} · CPU. GPU is the next piece."
            : $"Engine: the native library is not available. {native.UnavailableReason} Playback uses the pulse tone.";
    }

    private void UpdateBankStatus()
    {
        string? selected = BankList.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(selected))
        {
            BankNameText.Text = "No bank selected";
            BankStatusText.Text = "Add a voice bank folder to start.";
            return;
        }

        var status = VoiceBankScanner.Inspect(selected, _settings.ModelsRoot);
        BankNameText.Text = status.DisplayName;

        var detail = new List<string>();
        if (!string.IsNullOrWhiteSpace(status.Vendor))
        {
            detail.Add(status.Vendor);
        }

        if (!string.IsNullOrWhiteSpace(status.Language))
        {
            detail.Add(status.Language);
        }

        if (status.SupportLanguages.Count > 0)
        {
            detail.Add("supports " + string.Join(", ", status.SupportLanguages));
        }

        if (!string.IsNullOrWhiteSpace(status.Version))
        {
            detail.Add("format " + status.Version);
        }

        BankStatusText.Text = status.StatusText +
            (detail.Count > 0 ? " · " + string.Join(" · ", detail) : string.Empty) +
            (status.Kind == VoiceBankKind.NofsContainer ? " · " + status.Path : string.Empty);
    }

    private void BankList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (BankList.SelectedItem is string path)
        {
            _settings.SelectedBank = path;
            Save();
        }

        UpdateBankStatus();
    }

    private void BrowseModels_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Pick the shared engine models root",
            InitialDirectory = Directory.Exists(_settings.ModelsRoot) ? _settings.ModelsRoot : string.Empty
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _settings.ModelsRoot = dialog.FolderName;
        ModelsBox.Text = _settings.ModelsRoot;
        Save();
        UpdateModelsStatus();
        UpdateBankStatus();
    }

    private void AddBank_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Add a voice bank folder",
            Multiselect = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        bool added = false;
        foreach (string folder in dialog.FolderNames)
        {
            if (string.IsNullOrWhiteSpace(folder) ||
                _settings.VoiceBanks.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            _settings.VoiceBanks.Add(folder);
            BankList.Items.Add(folder);
            added = true;
        }

        if (!added)
        {
            return;
        }

        if (BankList.SelectedIndex < 0 && BankList.Items.Count > 0)
        {
            BankList.SelectedIndex = 0;
        }

        _settings.SelectedBank = BankList.SelectedItem as string ?? string.Empty;
        Save();
        UpdateBankStatus();
    }

    private void RemoveBank_Click(object sender, RoutedEventArgs e)
    {
        if (BankList.SelectedItem is not string path)
        {
            return;
        }

        _settings.VoiceBanks.RemoveAll(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
        BankList.Items.Remove(path);
        _settings.SelectedBank = BankList.SelectedItem as string ?? string.Empty;
        Save();
        UpdateBankStatus();
    }

    private void Rescan_Click(object sender, RoutedEventArgs e)
    {
        Save();
        UpdateModelsStatus();
        UpdatePhonemeStatus();
        UpdateBankStatus();
        RenderStatusText.Text = "Rescanned the selected bank.";
    }

    private void BrowsePhoneme_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Pick the SynthV folder or a clf-data / clf-data2 folder",
            InitialDirectory = Directory.Exists(_settings.PhonemeDataFolder) ? _settings.PhonemeDataFolder : string.Empty
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _settings.PhonemeDataFolder = dialog.FolderName;
        PhonemeBox.Text = _settings.PhonemeDataFolder;
        Save();
        UpdatePhonemeStatus();
    }

    private void Threads_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (int.TryParse(ThreadsBox.Text.Trim(), out int threads) && threads >= 1 && threads <= 64)
        {
            _settings.Threads = threads;
            Save();
            return;
        }

        RenderStatusText.Text = "Threads must be a number from 1 to 64.";
    }

    private void Device_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        // Index 1 is the greyed out GPU entry and cannot be selected.
        _settings.Device = SynthDevice.Cpu;
        Save();
    }

    private async void Render_Click(object sender, RoutedEventArgs e)
    {
        Save();

        if (_settings.ActiveVoiceBank() is null)
        {
            MessageBox.Show(
                this,
                "Add a voice bank folder first.",
                "Ses bankları",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Render the project to a WAV file",
            Filter = "WAV audio (*.wav)|*.wav",
            FileName = "VokalEdit render.wav",
            DefaultExt = ".wav",
            AddExtension = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        RenderStatusText.Text = "Rendering…";
        var result = await Task.Run(() => _renderer.RenderToFile(_song, _settings, dialog.FileName));

        if (!result.Ok)
        {
            RenderStatusText.Text = result.Error ?? "The render failed.";
            MessageBox.Show(
                this,
                result.Error ?? "The render failed.",
                "Ses bankları",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        string warnings = result.Warnings.Count > 0 ? " · " + string.Join(" ", result.Warnings) : string.Empty;
        RenderStatusText.Text =
            $"Wrote {result.SampleCount} samples ({result.DurationSeconds:0.00} s) in {result.RenderTimeMs} ms · {result.Engine}{warnings}";
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Save();
        Close();
    }
}
