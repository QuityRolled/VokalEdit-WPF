# VokalEdit

A Windows editor for vocal synth project files: open, edit and save notes, lyrics, pitch and tempo.

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/platform-Windows-0078D4.svg)](#download--run)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Build](https://github.com/QuityRolled/VokalEdit/actions/workflows/build.yml/badge.svg)](https://github.com/QuityRolled/VokalEdit/actions/workflows/build.yml)

VokalEdit is a small desktop editor for vocal synthesizer projects. It shows the notes on a piano roll. You can change lyrics, pitch, note timing, tempo and time signatures. Save keeps the parts of the original file that VokalEdit does not understand.

## Features

- Piano roll with notes, lyrics and pitch.
- Edit note start, length, pitch and lyric.
- Change tempo and time-signature data.
- Format-preserving save. Unknown fields, tracks, blocks and byte sequences are kept.
- Unchanged saves of the binary VoiSona and ACEP2 containers are byte-for-byte identical.
- Playback and Audio to Notes.
- Offline pitch and note detection with CREPE and Spotify Basic Pitch.
- Windows 10/11 app, built with .NET 8 and WPF.

## Supported formats

### Working

| Format | Extensions | Notes |
|---|---|---|
| Synthesizer V | `.svp` | Plain, zipped and UTF-16 project files. |
| VOCALOID | `.vsqx`, `.vsq`, `.vpr` | VOCALOID 2/3/4 XML, VOCALOID 2 binary and VOCALOID 5/6. |
| UTAU / OpenUtau | `.ust`, `.ustx` | Shift-JIS and UTF-8 UST files. |
| MIDI | `.mid`, `.midi` | Standard MIDI, including files with a VOCALOID VSQ chunk. |
| MusicXML | `.musicxml`, `.xml`, `.mxl` | Partwise, timewise and compressed MusicXML. |
| UtaFormatix | `.ufdata` | UtaFormatix data files. |
| CeVIO | `.ccs`, `.ccst` | CeVIO project and single-track files. |
| VoiSona | `.tssprj`, `.tssln`, `.tsmsln` | JSON/ZIP projects and real JUCE ValueTree solution files. |
| ACE Studio | `.acep`, `.acet` | ACEP2 zstd + CBOR projects and templates. |
| Piapro Studio | `.ppsf` | JSON and ZIP forms. |
| DeepVocal | `.dv` | DeepVocal/Sharpkey `SHARPKEY` project files. |
| VX-β | `.vxf` | VX-β project files. |
| TuneLab | `.tlp`, `.tlpx` | Plain JSON and CBOR forms. |
| Cadencii | `.xvsq` | Cadencii project files. |
| NIAONiao | `.nn` | Line-oriented text project files. |
| AISingers | `.aisp` | Two newline-separated JSON objects. |

### Partial

| Format | Extensions | Limit |
|---|---|---|
| DiffSinger | `.ds` | Reads notes and saves pitch and lyric changes. The format has no tempo or time-signature field, so 120 BPM and 4/4 are used. Timing, note count and slur changes are refused to avoid breaking phoneme timing. |
| ACE Studio | `.acep` | ACEP1 legacy encrypted JSON files are not supported. For ACEP2, the header `content_hash` and encrypted metadata are preserved but not recalculated. |
| Piapro Studio | `.ppsf` | Very old binary PPSF files are not supported. JSON and ZIP PPSF files work. |

### Not supported

| Format | Extensions | Reason |
|---|---|---|
| Cadencii | `.can` | No reliable reader or sample was found for this container. |
| Sharpkey | `.skp` | No reliable `.skp` schema or sample was found. LibreSVIP and UtaFormatix use `.sk` and `.dv`, not `.skp`. |
| Alter/Ego | `.ariax` | This is a preset file, not a song project. |

## Download / run

The Windows build is made by GitHub Actions.

- [Download the latest build artifact](https://github.com/QuityRolled/VokalEdit/actions/workflows/build.yml). Open the newest successful run and download `VokalEdit-win-x64`.
- [Download a tagged release](https://github.com/QuityRolled/VokalEdit/releases). Tag builds attach `VokalEdit-win-x64.zip` to the release.

The executable is unsigned. Windows SmartScreen will warn when you run it. Check that the file came from this repository before you choose **More info → Run anyway**.

The large CREPE model is not stored in this repository. VokalEdit downloads it from the Audio to Notes window when you need it. The smaller Basic Pitch model is included.

## Build from source

You need the **.NET 8 SDK**. Build and publish on Windows. On another OS, pass `-p:EnableWindowsTargeting=true` to the publish command.

```bash
git clone https://github.com/QuityRolled/VokalEdit.git
cd VokalEdit
dotnet restore VokalEdit.sln
dotnet build VokalEdit.sln -c Release
dotnet test tests/VokalEdit.Tests/VokalEdit.Tests.csproj -c Release
dotnet publish src/VokalEdit.App -c Release -r win-x64 --self-contained true -p:EnableWindowsTargeting=true -o dist/VokalEdit-win-x64
```

The published app is in `dist/VokalEdit-win-x64/VokalEdit.exe`.

## ACEP2 content hash warning

ACEP2 files have a `content_hash` field and encrypted metadata in the header. VokalEdit keeps those bytes. It does not recalculate the hash when the compressed content changes. The open-source ACEP2 reader ignores the hash, but a real ACE Studio build may check it. Keep a backup before you save an edited ACEP2 file.

## Third-party credits and licence

VokalEdit is released under the [MIT License](LICENSE).

Third-party notices are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt). Model credits are in [src/VokalEdit.App/models/LICENSES.txt](src/VokalEdit.App/models/LICENSES.txt).

Main third-party components:

- [ZstdSharp.Port](https://github.com/oleg-st/ZstdSharp) for zstd decoding and encoding. MIT.
- [NAudio](https://github.com/naudio/NAudio) and NAudio.Vorbis for audio. MIT.
- [WPF-UI](https://github.com/lepoco/wpfui) for the Windows UI. MIT.
- [YamlDotNet](https://github.com/aaubry/YamlDotNet) for USTX parsing. MIT.
- [ONNX Runtime](https://github.com/microsoft/onnxruntime) and DirectML for local audio analysis. MIT.
- [CREPE](https://github.com/marl/crepe) pitch model. MIT.
- [Spotify Basic Pitch](https://github.com/spotify/basic-pitch) note model. Apache-2.0.

Format knowledge comes from public documentation and open-source implementations, including DiffSinger, OpenUtau, LibreSVIP, UtaFormatix and the format projects themselves.
