use std::path::PathBuf;
use std::time::Instant;

use serde::{Deserialize, Serialize};

use crate::bank;
use crate::error::{Result, SynthError};
use crate::phonemes;
use crate::wav;

pub const ENGINE_ID: &str = "vokaledit-synth/silence";
pub const VERSION: &str = env!("CARGO_PKG_VERSION");

fn default_sample_rate() -> u32 {
    44_100
}

fn default_resolution() -> u32 {
    480
}

#[derive(Debug, Clone, Deserialize)]
pub struct TempoPoint {
    /// Position in ticks.
    pub position: f64,
    pub bpm: f64,
}

#[derive(Debug, Clone, Deserialize)]
pub struct MeterPoint {
    #[serde(default)]
    pub bar: u32,
    #[serde(default = "default_meter_numerator")]
    pub numerator: u32,
    #[serde(default = "default_meter_denominator")]
    pub denominator: u32,
}

fn default_meter_numerator() -> u32 {
    4
}

fn default_meter_denominator() -> u32 {
    4
}

#[derive(Debug, Clone, Deserialize)]
pub struct PitchBend {
    /// Offset from the note start, in ticks.
    #[serde(default)]
    pub offset: f64,
    #[serde(default)]
    pub semitones: f64,
}

#[derive(Debug, Clone, Deserialize)]
pub struct ScoreNote {
    /// Note start in ticks.
    #[serde(default)]
    pub start: f64,
    /// Note length in ticks.
    #[serde(default)]
    pub duration: f64,
    #[serde(default = "default_pitch")]
    pub pitch: i32,
    #[serde(default)]
    pub lyric: String,
    #[serde(default)]
    pub pitch_bends: Vec<PitchBend>,
}

fn default_pitch() -> i32 {
    60
}

#[derive(Debug, Clone, Deserialize)]
pub struct ScoreTrack {
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub notes: Vec<ScoreNote>,
}

#[derive(Debug, Clone, Deserialize)]
pub struct Score {
    #[serde(default = "default_resolution")]
    pub resolution: u32,
    #[serde(default)]
    pub tempo: Vec<TempoPoint>,
    #[serde(default)]
    pub meter: Vec<MeterPoint>,
    #[serde(default)]
    pub tracks: Vec<ScoreTrack>,
}

impl Score {
    /// End of the last note, in ticks.
    pub fn end_tick(&self) -> f64 {
        self.tracks
            .iter()
            .flat_map(|track| track.notes.iter())
            .map(|note| note.start.max(0.0) + note.duration.max(0.0))
            .fold(0.0, f64::max)
    }

    pub fn note_count(&self) -> usize {
        self.tracks.iter().map(|track| track.notes.len()).sum()
    }

    /// Converts a tick position to seconds with the score tempo map.
    pub fn seconds_at(&self, tick: f64) -> f64 {
        let resolution = self.resolution.max(1) as f64;
        let mut points: Vec<(f64, f64)> = self
            .tempo
            .iter()
            .filter(|point| point.bpm.is_finite() && point.bpm > 0.0)
            .map(|point| (point.position.max(0.0), point.bpm))
            .collect();
        points.sort_by(|a, b| a.0.total_cmp(&b.0));
        if points.is_empty() {
            points.push((0.0, 120.0));
        }

        let target = tick.max(0.0);
        let mut seconds = 0.0;

        for index in 0..points.len() {
            let (position, bpm) = points[index];
            let next = points.get(index + 1).map(|point| point.0).unwrap_or(f64::MAX);
            if target <= position {
                break;
            }
            let segment_end = next.min(target);
            if segment_end > position {
                seconds += (segment_end - position) / resolution / (bpm / 60.0);
            }
            if target <= next {
                break;
            }
        }

        seconds
    }
}

#[derive(Debug, Clone, Deserialize)]
pub struct RenderRequest {
    /// Voice bank folder or `.nofs` file. Optional: without it the library
    /// writes silence so the app keeps working with the simple synth.
    #[serde(default)]
    pub voice_bank_path: Option<String>,
    /// Folder that holds the shared `acoustic` / `duration` / `f0` / `vocoder`
    /// model folders.
    #[serde(default)]
    pub models_root: Option<String>,
    /// SynthV install folder or a direct `clf-data` / `clf-data2` folder.
    #[serde(default)]
    pub phoneme_data: Option<String>,
    #[serde(default = "default_sample_rate")]
    pub sample_rate: u32,
    #[serde(default)]
    pub threads: u32,
    pub output_path: String,
    pub score: Score,
}

#[derive(Debug, Clone, Serialize)]
pub struct RenderResponse {
    pub ok: bool,
    pub engine: String,
    pub engine_version: String,
    pub output: String,
    pub sample_count: u32,
    pub sample_rate: u32,
    pub duration_seconds: f64,
    pub render_time_ms: u64,
    pub notes: usize,
    pub threads: u32,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub voice_bank: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub bank_kind: Option<String>,
    #[serde(skip_serializing_if = "Vec::is_empty")]
    pub models: Vec<ModelReport>,
    #[serde(skip_serializing_if = "Vec::is_empty")]
    pub warnings: Vec<String>,
}

#[derive(Debug, Clone, Serialize)]
pub struct ModelReport {
    pub role: String,
    pub path: String,
}

const MAX_DURATION_SECONDS: f64 = 60.0 * 30.0;

/// Renders one request JSON document and returns the response JSON document.
/// Errors are normal response JSON with `ok: false`, never a Rust panic.
pub fn render_json(request_json: &str) -> String {
    match render(request_json) {
        Ok(response) => serde_json::to_string(&response).unwrap_or_else(|error| {
            error_json(&format!("Could not encode the response JSON: {error}"))
        }),
        Err(error) => error_json(error.message()),
    }
}

pub fn error_json(message: &str) -> String {
    serde_json::json!({
        "ok": false,
        "engine": ENGINE_ID,
        "engine_version": VERSION,
        "error": message,
    })
    .to_string()
}

pub fn render(request_json: &str) -> Result<RenderResponse> {
    let started = Instant::now();
    let request: RenderRequest = serde_json::from_str(request_json)
        .map_err(|error| SynthError::new(format!("Invalid render request JSON: {error}")))?;

    if request.output_path.trim().is_empty() {
        return Err(SynthError::new(
            "The render request has no output_path".to_string(),
        ));
    }
    if !(8_000..=192_000).contains(&request.sample_rate) {
        return Err(SynthError::new(format!(
            "Unsupported sample rate: {}",
            request.sample_rate
        )));
    }

    let mut warnings: Vec<String> = Vec::new();
    let mut models = Vec::new();
    let mut bank_kind = None;
    let mut bank_name = None;

    if let Some(bank_path) = request.voice_bank_path.as_deref().filter(|path| !path.trim().is_empty()) {
        let path = PathBuf::from(bank_path);
        let bank = bank::load_bank(&path)?;
        bank_name = Some(format!("{} ({})", bank.profile.name, bank.profile.vendor));
        bank_kind = Some(bank.kind.as_str().to_string());

        let models_root = request
            .models_root
            .as_deref()
            .filter(|root| !root.trim().is_empty())
            .ok_or_else(|| {
                SynthError::new(
                    "A voice bank is set but the shared models root is empty. Pick the folder that holds acoustic, duration, f0 and vocoder."
                        .to_string(),
                )
            })?;
        let resolved = bank::require_models(&PathBuf::from(models_root), &bank.profile, &path)?;
        for (role, found) in [
            ("acoustic", &resolved.acoustic),
            ("duration", &resolved.duration),
            ("f0", &resolved.f0),
            ("vocoder", &resolved.vocoder),
        ] {
            if let Some(file) = found {
                models.push(ModelReport {
                    role: role.to_string(),
                    path: file.display().to_string(),
                });
            }
        }
        warnings.push(
            "The four neural models were found. Neural inference is not ported into this library yet, so this file is silence."
                .to_string(),
        );
    } else {
        warnings.push(
            "No voice bank is set, so this library wrote silence. Select a bank on the Ses bankları page."
                .to_string(),
        );
    }

    if let Some(folder) = request.phoneme_data.as_deref().filter(|path| !path.trim().is_empty()) {
        let info = phonemes::detect(&PathBuf::from(folder));
        warnings.push(format!("Phoneme data: {}", info.summary()));
    }

    let end_tick = request.score.end_tick();
    let mut seconds = request.score.seconds_at(end_tick);
    if !seconds.is_finite() || seconds < 0.0 {
        seconds = 0.0;
    }
    seconds = seconds.min(MAX_DURATION_SECONDS);
    // A short tail keeps very short projects audible as a real file.
    seconds = seconds.max(0.05);

    let sample_count = (seconds * request.sample_rate as f64).ceil() as u32;
    let samples = vec![0.0f32; sample_count as usize];
    let output = PathBuf::from(&request.output_path);
    wav::write_mono_16(&output, &samples, request.sample_rate)?;

    Ok(RenderResponse {
        ok: true,
        engine: ENGINE_ID.to_string(),
        engine_version: VERSION.to_string(),
        output: output.display().to_string(),
        sample_count,
        sample_rate: request.sample_rate,
        duration_seconds: (sample_count as f64) / (request.sample_rate as f64),
        render_time_ms: started.elapsed().as_millis() as u64,
        notes: request.score.note_count(),
        threads: request.threads,
        voice_bank: bank_name,
        bank_kind,
        models,
        warnings,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_path(name: &str) -> PathBuf {
        std::env::temp_dir().join(format!(
            "vokaledit-synth-render-{name}-{}.wav",
            std::process::id()
        ))
    }

    #[test]
    fn tempo_map_converts_ticks_to_seconds() {
        let score: Score = serde_json::from_str(
            r#"{"resolution":480,"tempo":[{"position":0,"bpm":120}],"tracks":[]}"#,
        )
        .expect("score");
        assert!((score.seconds_at(480.0) - 0.5).abs() < 1e-9);
        assert!((score.seconds_at(1920.0) - 2.0).abs() < 1e-9);
    }

    #[test]
    fn a_tempo_change_is_followed() {
        let score: Score = serde_json::from_str(
            r#"{"resolution":480,"tempo":[{"position":0,"bpm":120},{"position":1920,"bpm":60}],"tracks":[]}"#,
        )
        .expect("score");
        assert!((score.seconds_at(1920.0) - 2.0).abs() < 1e-9);
        assert!((score.seconds_at(2880.0) - 4.0).abs() < 1e-9);
    }

    #[test]
    fn a_request_without_a_bank_writes_silence() {
        let output = temp_path("silence");
        let request = format!(
            r#"{{"output_path":"{}","sample_rate":8000,"score":{{"resolution":480,"tempo":[{{"position":0,"bpm":120}}],"tracks":[{{"name":"Lead","notes":[{{"start":0,"duration":960,"pitch":60,"lyric":"a"}}]}}]}}}}"#,
            output.display().to_string().replace('\\', "\\\\")
        );

        let response = render(&request).expect("render");
        assert!(response.ok);
        assert_eq!(response.notes, 1);
        assert_eq!(response.sample_count, 8000);
        assert_eq!(wav::count_samples(&output).expect("count"), 8000);
        assert!(response.warnings.iter().any(|line| line.contains("silence")));
        std::fs::remove_file(&output).ok();
    }

    #[test]
    fn a_missing_model_is_a_readable_error() {
        let root = std::env::temp_dir().join(format!(
            "vokaledit-synth-render-missing-{}",
            std::process::id()
        ));
        let _ = std::fs::remove_dir_all(&root);
        std::fs::create_dir_all(&root).expect("root");
        std::fs::write(
            root.join("info.1.0.0.nofs"),
            r#"{"name":"Broken","acoustic":"a","duration":"d","f0":"f","vocoder":"v"}"#,
        )
        .expect("profile");
        let models = root.join("models");
        std::fs::create_dir_all(&models).expect("models");

        let output = temp_path("missing");
        let json = serde_json::json!({
            "voice_bank_path": root.display().to_string(),
            "models_root": models.display().to_string(),
            "output_path": output.display().to_string(),
            "score": {"tempo":[{"position":0,"bpm":120}],"tracks":[]}
        })
        .to_string();

        let response_json = render_json(&json);
        let value: serde_json::Value = serde_json::from_str(&response_json).expect("json");
        assert_eq!(value["ok"], serde_json::Value::Bool(false));
        let error = value["error"].as_str().expect("error text");
        assert!(error.contains("missing model"), "{error}");
        assert!(!output.exists());
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn broken_request_json_returns_error_json() {
        let value: serde_json::Value =
            serde_json::from_str(&render_json("{not json")).expect("json");
        assert_eq!(value["ok"], serde_json::Value::Bool(false));
        assert!(value["error"]
            .as_str()
            .expect("error")
            .contains("Invalid render request JSON"));
    }
}
