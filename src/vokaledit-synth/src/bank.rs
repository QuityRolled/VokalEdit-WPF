// Voice bank loading for VokalEdit.
//
// The folder layout, the `info.<version>.nofs` profile names and the model
// hash idea come from RynthVX (https://github.com/ItsPoofy/rynthvx),
// src/synthesis/voice/{catalog,config,nofs}.rs and src/synthesis/install/folders.rs.
// Copyright (c) 2026 rynthvx. MIT licence, see LICENSE-RYNTHVX in this folder.
// RynthVX resolves the same four stage hashes; the code below is a small
// adapter for the VokalEdit C ABI, not the original app code.

use std::path::{Path, PathBuf};

use serde_json::Value;

use crate::error::{Result, SynthError};
use crate::nofs::{self, NofsArchive};

pub const MODEL_ROLES: [&str; 4] = ["acoustic", "duration", "f0", "vocoder"];
pub const ACOUSTIC_FALLBACK: &str = "base_model_opus.dnni";
const MAX_PROFILE_BYTES: usize = 64 * 1024;

/// The four model hashes a voice bank profile names.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct ModelHashes {
    pub acoustic: String,
    pub duration: String,
    pub f0: String,
    pub vocoder: String,
}

impl ModelHashes {
    pub fn get(&self, role: &str) -> &str {
        match role {
            "acoustic" => &self.acoustic,
            "duration" => &self.duration,
            "f0" => &self.f0,
            "vocoder" => &self.vocoder,
            _ => "",
        }
    }

    /// True when all four hashes are present.
    pub fn is_complete(&self) -> bool {
        MODEL_ROLES.iter().all(|role| !self.get(role).is_empty())
    }
}

/// How the bank was stored on disk.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum BankKind {
    /// A folder with a plain JSON `info.<version>.nofs` profile (SV1/SV2/Flat).
    ProfileJson,
    /// A `.nofs` container archive (magic 80 F5 00 00 0A 00 00 00).
    NofsContainer,
}

impl BankKind {
    pub fn as_str(self) -> &'static str {
        match self {
            BankKind::ProfileJson => "profile-json",
            BankKind::NofsContainer => "nofs-container",
        }
    }
}

#[derive(Debug, Clone)]
pub struct VoiceProfile {
    pub name: String,
    pub vendor: String,
    pub language: String,
    pub support_languages: Vec<String>,
    pub version: String,
    pub hashes: ModelHashes,
}

impl VoiceProfile {
    /// Parses a profile JSON document. Unknown keys are ignored on purpose: SV1,
    /// SV2 and Flat banks all carry extra fields that this library does not use.
    pub fn parse_json(text: &str) -> Result<Self> {
        let value: Value = serde_json::from_str(text)
            .map_err(|error| SynthError::new(format!("Voice profile is not valid JSON: {error}")))?;
        let object = value
            .as_object()
            .ok_or_else(|| SynthError::new("Voice profile has no JSON object at its root".to_string()))?;

        let name = text_field(&value, &["name", "Name", "displayName", "display_name"])
            .unwrap_or_else(|| "Unnamed voice".to_string());
        let vendor = text_field(&value, &["vendor", "Vendor", "company", "author"])
            .unwrap_or_else(|| "Unknown vendor".to_string());
        let language = text_field(&value, &["language", "Language", "defaultLanguage"])
            .unwrap_or_else(|| "unknown".to_string());
        let support_languages = list_field(&value, &["support_languages", "supportLanguages", "languages"]);
        let version = text_field(&value, &["version", "Version", "formatVersion"])
            .unwrap_or_else(|| "0".to_string());

        let mut hashes = ModelHashes::default();
        for role in MODEL_ROLES {
            hashes_set(
                &mut hashes,
                role,
                hash_field(object, role),
            );
        }

        Ok(Self {
            name,
            vendor: vendor.trim().to_string(),
            language: language.trim().to_string(),
            support_languages,
            version,
            hashes,
        })
    }
}

fn hashes_set(hashes: &mut ModelHashes, role: &str, value: Option<String>) {
    if let Some(hash) = value {
        match role {
            "acoustic" => hashes.acoustic = hash,
            "duration" => hashes.duration = hash,
            "f0" => hashes.f0 = hash,
            "vocoder" => hashes.vocoder = hash,
            _ => {}
        }
    }
}

fn hash_field(object: &serde_json::Map<String, Value>, role: &str) -> Option<String> {
    let direct = format!("{role}Hash");
    for key in [role, direct.as_str()] {
        if let Some(value) = object.get(key) {
            if let Some(text) = json_scalar(value) {
                return Some(text);
            }
        }
    }
    // Some profiles group the hashes, for example {"models": {"f0": "..."}}.
    for group in ["models", "engines", "stageModels", "modelFiles"] {
        if let Some(Value::Object(inner)) = object.get(group) {
            for key in [role, direct.as_str()] {
                if let Some(text) = inner.get(key).and_then(json_scalar) {
                    return Some(text);
                }
            }
        }
    }
    None
}

fn json_scalar(value: &Value) -> Option<String> {
    match value {
        Value::String(text) if !text.trim().is_empty() => Some(text.trim().to_string()),
        Value::Number(number) => Some(number.to_string()),
        Value::Object(inner) => inner
            .get("hash")
            .or_else(|| inner.get("id"))
            .and_then(json_scalar),
        _ => None,
    }
}

fn text_field(value: &Value, keys: &[&str]) -> Option<String> {
    let object = value.as_object()?;
    for key in keys {
        if let Some(Value::String(text)) = object.get(*key) {
            if !text.trim().is_empty() {
                return Some(text.trim().to_string());
            }
        }
    }
    None
}

fn list_field(value: &Value, keys: &[&str]) -> Vec<String> {
    let Some(object) = value.as_object() else {
        return Vec::new();
    };
    for key in keys {
        match object.get(*key) {
            Some(Value::Array(items)) => {
                return items
                    .iter()
                    .filter_map(|item| item.as_str().map(|text| text.trim().to_string()))
                    .filter(|text| !text.is_empty())
                    .collect();
            }
            Some(Value::String(text)) if !text.trim().is_empty() => {
                return text
                    .split([',', ';'])
                    .map(|part| part.trim().to_string())
                    .filter(|part| !part.is_empty())
                    .collect();
            }
            _ => {}
        }
    }
    Vec::new()
}

#[derive(Debug, Clone)]
pub struct VoiceBank {
    pub path: PathBuf,
    pub kind: BankKind,
    pub profile: VoiceProfile,
}

/// Loads a bank from a voice bank folder, a JSON profile or a `.nofs` file.
pub fn load_bank(path: &Path) -> Result<VoiceBank> {
    if !path.exists() {
        return Err(SynthError::new(format!(
            "Voice bank path does not exist: {}",
            path.display()
        )));
    }

    let candidates = profile_candidates(path)?;
    let mut last_error = None;

    for candidate in &candidates {
        match load_single(candidate) {
            Ok(bank) => return Ok(bank),
            Err(error) => last_error = Some(error),
        }
    }

    Err(last_error.unwrap_or_else(|| {
        SynthError::new(format!(
            "No voice profile in {} (expected info.<version>.nofs or a .nofs archive)",
            path.display()
        ))
    }))
}

fn profile_candidates(path: &Path) -> Result<Vec<PathBuf>> {
    if path.is_file() {
        return Ok(vec![path.to_path_buf()]);
    }
    if !path.is_dir() {
        return Err(SynthError::new(format!(
            "Voice bank path is not a file or folder: {}",
            path.display()
        )));
    }

    let mut candidates: Vec<PathBuf> = Vec::new();
    let entries = std::fs::read_dir(path)?;
    for entry in entries.flatten() {
        let file = entry.path();
        if !file.is_file() {
            continue;
        }
        let name = file
            .file_name()
            .map(|name| name.to_string_lossy().to_ascii_lowercase())
            .unwrap_or_default();
        if name.starts_with("info.") && name.ends_with(".nofs") {
            candidates.push(file);
        } else if name == "profile.json" || name == "voice.json" {
            candidates.push(file);
        }
    }
    if candidates.is_empty() {
        for entry in std::fs::read_dir(path)?.flatten() {
            let file = entry.path();
            if file
                .extension()
                .is_some_and(|ext| ext.eq_ignore_ascii_case("nofs"))
            {
                candidates.push(file);
            }
        }
    }
    candidates.sort();
    Ok(candidates)
}

fn load_single(file: &Path) -> Result<VoiceBank> {
    let bytes = std::fs::read(file)?;
    if nofs::is_nofs_container(&bytes) {
        let profile = read_container_profile(file)?;
        return Ok(VoiceBank {
            path: file.to_path_buf(),
            kind: BankKind::NofsContainer,
            profile,
        });
    }

    if bytes.len() > MAX_PROFILE_BYTES {
        return Err(SynthError::new(format!(
            "Voice profile is larger than {MAX_PROFILE_BYTES} bytes: {}",
            file.display()
        )));
    }

    let text = String::from_utf8(bytes)?;
    let mut profile = VoiceProfile::parse_json(text.trim_start_matches('\u{feff}'))?;
    if profile.version == "0" {
        if let Some(version) = version_from_name(file) {
            profile.version = version;
        }
    }
    Ok(VoiceBank {
        path: file.to_path_buf(),
        kind: BankKind::ProfileJson,
        profile,
    })
}

fn version_from_name(file: &Path) -> Option<String> {
    let name = file.file_name()?.to_string_lossy().to_ascii_lowercase();
    let stem = name.strip_prefix("info.")?.strip_suffix(".nofs")?;
    Some(stem.to_string())
}

fn read_container_profile(file: &Path) -> Result<VoiceProfile> {
    let mut archive = NofsArchive::open(file)?;
    let count = archive.records.len();
    for index in 0..count {
        if archive.records[index].key.len() > 128 {
            continue;
        }
        let value = match archive.prefix(index, MAX_PROFILE_BYTES) {
            Ok(value) => value,
            Err(_) => continue,
        };
        let Ok(text) = String::from_utf8(value) else {
            continue;
        };
        let trimmed = text.trim();
        if !trimmed.starts_with('{') {
            continue;
        }
        if let Ok(profile) = VoiceProfile::parse_json(trimmed) {
            if !profile.name.is_empty() && profile.name != "Unnamed voice" {
                return Ok(profile);
            }
        }
    }

    Err(SynthError::new(format!(
        "The NOFS archive has no JSON voice profile: {}",
        file.display()
    )))
}

/// One resolved model file per role, plus a readable status line.
#[derive(Debug, Clone, Default)]
pub struct ResolvedModels {
    pub acoustic: Option<PathBuf>,
    pub duration: Option<PathBuf>,
    pub f0: Option<PathBuf>,
    pub vocoder: Option<PathBuf>,
    pub missing: Vec<String>,
}

impl ResolvedModels {
    pub fn is_ready(&self) -> bool {
        self.missing.is_empty() && self.acoustic.is_some()
    }

    pub fn status_line(&self) -> String {
        if self.is_ready() {
            return "Ready".to_string();
        }
        format!("missing model: {}", self.missing.join(", "))
    }
}

/// Finds the four model files under `models_root/<role>/<hash>.dnni`.
pub fn resolve_models(models_root: &Path, hashes: &ModelHashes) -> ResolvedModels {
    let mut resolved = ResolvedModels::default();

    for role in MODEL_ROLES {
        let hash = hashes.get(role);
        if hash.is_empty() {
            resolved.missing.push(format!("{role} (no hash in profile)"));
            continue;
        }
        if !is_safe_hash(hash) {
            resolved.missing
                .push(format!("{role} (invalid hash \"{hash}\")"));
            continue;
        }

        let folder = models_root.join(role);
        let candidate = folder.join(format!("{hash}.dnni"));
        let mut found = candidate.is_file().then_some(candidate);

        if found.is_none() && role == "acoustic" {
            let fallback = folder.join(ACOUSTIC_FALLBACK);
            found = fallback.is_file().then_some(fallback);
        }

        match found {
            Some(path) => match role {
                "acoustic" => resolved.acoustic = Some(path),
                "duration" => resolved.duration = Some(path),
                "f0" => resolved.f0 = Some(path),
                "vocoder" => resolved.vocoder = Some(path),
                _ => {}
            },
            None => resolved
                .missing
                .push(format!("{role} (hash {hash})")),
        }
    }

    resolved
}

/// Like `resolve_models`, but turns a missing model into a readable error.
pub fn require_models(
    models_root: &Path,
    profile: &VoiceProfile,
    bank_path: &Path,
) -> Result<ResolvedModels> {
    let resolved = resolve_models(models_root, &profile.hashes);
    if resolved.is_ready() {
        return Ok(resolved);
    }

    let details = MODEL_ROLES
        .iter()
        .filter(|role| {
            resolved
                .missing
                .iter()
                .any(|missing| missing.starts_with(**role))
        })
        .map(|role| {
            let hash = profile.hashes.get(role);
            if hash.is_empty() {
                format!("{role}: no hash in the profile")
            } else {
                format!(
                    "{role}: {}",
                    models_root.join(role).join(format!("{hash}.dnni")).display()
                )
            }
        })
        .collect::<Vec<_>>()
        .join("; ");

    Err(SynthError::new(format!(
        "missing model for {} ({}): {}",
        profile.name,
        bank_path.display(),
        details
    )))
}

fn is_safe_hash(hash: &str) -> bool {
    !hash.is_empty()
        && hash.len() <= 96
        && hash
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || c == '-' || c == '_' || c == '.')
        && !hash.contains("..")
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_dir(name: &str) -> PathBuf {
        let dir = std::env::temp_dir().join(format!(
            "vokaledit-synth-bank-{name}-{}",
            std::process::id()
        ));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).expect("temp dir");
        dir
    }

    const PROFILE: &str = r#"{
        "name": "Test Voice",
        "vendor": "Example",
        "language": "japanese",
        "support_languages": ["japanese", "english"],
        "acoustic": "2c233d8e9b19f1f4dc0276ba3a5542c1",
        "vocoder": "b0dbc93ad9636601a8a24425788a884e",
        "duration": "7b0ea690ada94b4484b50d9d64a21cae",
        "f0": "dcee89442f69984189a5b2aedbf9f090"
    }"#;

    #[test]
    fn parses_the_four_hashes_and_the_languages() {
        let profile = VoiceProfile::parse_json(PROFILE).expect("profile");
        assert_eq!(profile.name, "Test Voice");
        assert_eq!(profile.vendor, "Example");
        assert_eq!(profile.language, "japanese");
        assert_eq!(profile.support_languages, ["japanese", "english"]);
        assert_eq!(
            profile.hashes.f0,
            "dcee89442f69984189a5b2aedbf9f090"
        );
        assert!(profile.hashes.is_complete());
    }

    #[test]
    fn reads_hashes_from_a_nested_group() {
        let text = r#"{"name":"N","models":{"acoustic":"a1","duration":"d1","f0":{"hash":"f1"},"vocoder":"v1"}}"#;
        let profile = VoiceProfile::parse_json(text).expect("profile");
        assert_eq!(profile.hashes.acoustic, "a1");
        assert_eq!(profile.hashes.f0, "f1");
        assert!(profile.hashes.is_complete());
    }

    #[test]
    fn rejects_text_that_is_not_json() {
        assert!(VoiceProfile::parse_json("not json").is_err());
    }

    #[test]
    fn loads_a_folder_with_an_info_profile() {
        let root = temp_dir("folder");
        std::fs::write(root.join("info.1.0.0.nofs"), PROFILE).expect("write profile");
        let bank = load_bank(&root).expect("bank");
        assert_eq!(bank.kind, BankKind::ProfileJson);
        assert_eq!(bank.profile.name, "Test Voice");
        assert_eq!(bank.profile.version, "1.0.0");
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn resolves_all_four_models() {
        let root = temp_dir("models-ok");
        let profile = VoiceProfile::parse_json(PROFILE).expect("profile");
        for role in MODEL_ROLES {
            let folder = root.join(role);
            std::fs::create_dir_all(&folder).expect("role folder");
            std::fs::write(
                folder.join(format!("{}.dnni", profile.hashes.get(role))),
                b"model",
            )
            .expect("model file");
        }

        let resolved = resolve_models(&root, &profile.hashes);
        assert!(resolved.is_ready());
        assert_eq!(resolved.status_line(), "Ready");
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn reports_the_missing_model_by_name() {
        let root = temp_dir("models-missing");
        let profile = VoiceProfile::parse_json(PROFILE).expect("profile");
        for role in ["acoustic", "duration", "vocoder"] {
            let folder = root.join(role);
            std::fs::create_dir_all(&folder).expect("role folder");
            std::fs::write(
                folder.join(format!("{}.dnni", profile.hashes.get(role))),
                b"model",
            )
            .expect("model file");
        }

        let resolved = resolve_models(&root, &profile.hashes);
        assert!(!resolved.is_ready());
        assert_eq!(resolved.missing.len(), 1);
        assert!(resolved.status_line().contains("missing model: f0"));

        let error = require_models(&root, &profile, Path::new("bank")).expect_err("error");
        assert!(error.message().contains("missing model"));
        assert!(error.message().contains("dcee89442f69984189a5b2aedbf9f090"));
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn flat_banks_use_the_audio_fallback_model() {
        let root = temp_dir("models-flat");
        let profile = VoiceProfile::parse_json(PROFILE).expect("profile");
        for role in MODEL_ROLES {
            let folder = root.join(role);
            std::fs::create_dir_all(&folder).expect("role folder");
            if role != "acoustic" {
                std::fs::write(
                    folder.join(format!("{}.dnni", profile.hashes.get(role))),
                    b"model",
                )
                .expect("model file");
            }
        }
        std::fs::write(
            root.join("acoustic").join(ACOUSTIC_FALLBACK),
            b"base model",
        )
        .expect("base model");

        let resolved = resolve_models(&root, &profile.hashes);
        assert!(resolved.is_ready());
        assert!(resolved
            .acoustic
            .as_ref()
            .is_some_and(|path| path.ends_with(ACOUSTIC_FALLBACK)));
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn a_hash_with_a_path_separator_is_rejected() {
        let mut hashes = ModelHashes::default();
        hashes.f0 = "../evil".to_string();
        let resolved = resolve_models(Path::new("/nowhere"), &hashes);
        assert!(!resolved.is_ready());
        assert!(resolved.missing.iter().any(|item| item.contains("invalid hash")));
    }
}
