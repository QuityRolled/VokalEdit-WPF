# vokaledit-synth

The synthesis library behind VokalEdit. It is a Rust `cdylib` named
`vokaledit_synth.dll` and it sits next to `VokalEdit.exe`. There is no second
application, no sidecar process and no console window: the C# app calls three C
functions in the same process.

## Build

```
cd src/vokaledit-synth
cargo build --release --target x86_64-pc-windows-msvc
cargo test --release --target x86_64-pc-windows-msvc
```

CI (`.github/workflows/build.yml`) runs the same two commands on
`windows-latest`, then copies the DLL into the published app folder. The crate
is not a C# project, so `VokalEdit.sln` does not contain it; the solution build
step is the cargo build in the workflow.

## C ABI

```c
const char* vokaledit_synth_version(void);
char*       vokaledit_synth_render(const char* request_json);
void        vokaledit_synth_free_string(char* text);
```

The version pointer is static and must not be freed. A render result must be
released with `vokaledit_synth_free_string`. Errors are JSON with
`"ok": false` and an `"error"` string; no panic crosses the boundary.

### Request

```json
{
  "voice_bank_path": "C:\\banks\\MyVoice",
  "models_root": "C:\\VokalEditModels",
  "phoneme_data": "C:\\Program Files\\Synthesizer V Studio\\resources",
  "sample_rate": 44100,
  "threads": 4,
  "output_path": "C:\\out\\render.wav",
  "score": {
    "resolution": 705600000,
    "tempo": [{ "position": 0, "bpm": 120 }],
    "meter": [{ "bar": 0, "numerator": 4, "denominator": 4 }],
    "tracks": [{
      "name": "Lead",
      "notes": [{
        "start": 0,
        "duration": 705600000,
        "pitch": 60,
        "lyric": "a",
        "pitch_bends": [{ "offset": 0, "semitones": 0 }]
      }]
    }]
  }
}
```

`resolution` is ticks per quarter note. The app sends Synthesizer V blicks
(705600000 per quarter), so every position is a blick count.

### Result

```json
{
  "ok": true,
  "engine": "vokaledit-synth/silence",
  "engine_version": "0.1.0",
  "output": "C:\\out\\render.wav",
  "sample_count": 44100,
  "sample_rate": 44100,
  "duration_seconds": 1.0,
  "render_time_ms": 3,
  "notes": 1,
  "threads": 4,
  "voice_bank": "My Voice (Vendor)",
  "bank_kind": "profile-json",
  "models": [{ "role": "f0", "path": "...\\f0\\<hash>.dnni" }],
  "warnings": ["..."]
}
```

A failure returns:

```json
{ "ok": false, "engine": "vokaledit-synth/silence", "error": "missing model for ...: f0: ..." }
```

## What is ported today

Taken from RynthVX (MIT, https://github.com/ItsPoofy/rynthvx):

- `src/synthesis/voice/nofs/container.rs` — the `.nofs` container reader, kept
  close to the original (`src/nofs.rs`).
- `src/synthesis/settings/phoneme_data.rs` — the `clf-data` / `clf-data2` file
  markers and folder search (`src/phonemes.rs`).
- the voice bank profile fields and the four stage hashes from
  `src/synthesis/voice/{catalog,config}.rs` (`src/bank.rs`, adapted).

Not ported yet: the neural stage (`synthesis/inference`, the duration / f0 /
acoustic / vocoder stages), the DSP stages, the engine scheduler and the app
runtime. Those modules depend on app state and on `egui`, which this crate must
not have. Until they land, a render writes silence, and a bank whose models are
missing returns a clear error naming the model.

No model file and nothing from Dreamtonics is part of this repository or of the
installer. The library only reads folders the user picks.
