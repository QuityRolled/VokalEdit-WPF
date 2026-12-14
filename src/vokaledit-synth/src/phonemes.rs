// Adapted from RynthVX (https://github.com/ItsPoofy/rynthvx),
// src/synthesis/settings/phoneme_data.rs.
// Copyright (c) 2026 rynthvx. MIT licence, see LICENSE-RYNTHVX in this folder.
//
// The file names that decide "this folder holds phoneme data" are the original
// ones. The catalog/version types around them were app code, so this module
// keeps only the folder search.

use std::path::{Path, PathBuf};

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PhonemeDataInfo {
    /// The folder the user picked (the SynthV install folder or a direct data folder).
    pub configured: PathBuf,
    /// `clf-data` (SV1) when present.
    pub sv1: Option<PathBuf>,
    /// `clf-data2` (SV2) when present.
    pub sv2: Option<PathBuf>,
}

impl PhonemeDataInfo {
    pub fn summary(&self) -> String {
        match (&self.sv1, &self.sv2) {
            (Some(_), Some(_)) => "clf-data and clf-data2 found".to_string(),
            (Some(_), None) => "clf-data found (SV1)".to_string(),
            (None, Some(_)) => "clf-data2 found (SV2)".to_string(),
            (None, None) => "no phoneme data found".to_string(),
        }
    }
}

const SV1_MARKERS: [&str; 5] = [
    "japanese-romaji-phones.txt",
    "english-arpabet-phones.txt",
    "mandarin-xsampa-phones.txt",
    "phoneme-table.tsv",
    "japanese-romaji-phones.data",
];

const SV2_MARKERS: [&str; 2] = ["phoneme-table.tsv", "english-arpabet-phones.data"];

/// True when a folder holds the SV1 (`clf-data`) phoneme files.
pub fn has_sv1_files(directory: &Path) -> bool {
    has_any(directory, &SV1_MARKERS) || has_legacy_table(directory)
}

/// True when a folder holds the SV2 (`clf-data2`) phoneme files.
pub fn has_sv2_files(directory: &Path) -> bool {
    has_any(directory, &SV2_MARKERS)
}

fn has_any(directory: &Path, names: &[&str]) -> bool {
    directory.is_dir() && names.iter().any(|name| directory.join(name).is_file())
}

fn has_legacy_table(directory: &Path) -> bool {
    let Ok(entries) = std::fs::read_dir(directory) else {
        return false;
    };
    entries.flatten().any(|entry| {
        let filename = entry.file_name();
        let name = filename.to_string_lossy();
        let modern = name
            .strip_suffix("-phones.txt")
            .is_some_and(|stem| stem.contains('-'));
        let old = name.ends_with(".txt")
            && name.contains('-')
            && !name.ends_with("-dict.txt")
            && !name.starts_with("cedict-");
        (modern || old) && entry.path().is_file()
    })
}

/// Finds `clf-data` / `clf-data2` under a folder the user picked, or under its
/// `resources` subfolder (the SynthV install layout).
pub fn detect(configured: &Path) -> PhonemeDataInfo {
    let mut info = PhonemeDataInfo {
        configured: configured.to_path_buf(),
        sv1: None,
        sv2: None,
    };

    if configured.is_dir() {
        if has_sv1_files(configured) {
            info.sv1 = Some(configured.to_path_buf());
        }
        if has_sv2_files(configured) {
            info.sv2 = Some(configured.to_path_buf());
        }
    }

    for base in [configured.to_path_buf(), configured.join("resources")] {
        let sv1 = base.join("clf-data");
        if info.sv1.is_none() && has_sv1_files(&sv1) {
            info.sv1 = Some(sv1);
        }

        let sv2 = base.join("clf-data2");
        if info.sv2.is_none() && has_sv2_files(&sv2) {
            info.sv2 = Some(sv2);
        }
    }

    info
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_dir(name: &str) -> PathBuf {
        let dir = std::env::temp_dir().join(format!(
            "vokaledit-synth-phonemes-{name}-{}",
            std::process::id()
        ));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).expect("temp dir");
        dir
    }

    #[test]
    fn finds_both_folders_under_a_synthv_install() {
        let root = temp_dir("install");
        let resources = root.join("resources");
        std::fs::create_dir_all(resources.join("clf-data")).expect("sv1");
        std::fs::create_dir_all(resources.join("clf-data2")).expect("sv2");
        std::fs::write(
            resources.join("clf-data").join("english-arpabet-phones.txt"),
            "aa",
        )
        .expect("sv1 file");
        std::fs::write(
            resources.join("clf-data2").join("phoneme-table.tsv"),
            "x\tl",
        )
        .expect("sv2 file");

        let info = detect(&root);
        assert!(info.sv1.is_some(), "clf-data must be found");
        assert!(info.sv2.is_some(), "clf-data2 must be found");
        assert!(info.summary().contains("clf-data"));
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn reports_nothing_for_an_empty_folder() {
        let root = temp_dir("empty");
        let info = detect(&root);
        assert!(info.sv1.is_none());
        assert!(info.sv2.is_none());
        assert_eq!(info.summary(), "no phoneme data found");
        std::fs::remove_dir_all(&root).ok();
    }
}
