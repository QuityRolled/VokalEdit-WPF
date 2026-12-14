use std::path::PathBuf;

use vokaledit_synth::nofs::{is_nofs_container, NofsArchive};
use vokaledit_synth::nofs::NOFS_MAGIC;

const INDEX_START: usize = 16;
const INDEX_BYTES: usize = 4096;
const RECORDS_START: usize = INDEX_START + INDEX_BYTES;

fn record(key: &[u8], value: &[u8]) -> Vec<u8> {
    let total = 16 + key.len() + value.len();
    let mut bytes = Vec::with_capacity(total);
    bytes.extend_from_slice(&(total as u32).to_le_bytes());
    bytes.extend_from_slice(&1u16.to_le_bytes());
    bytes.extend_from_slice(&(key.len() as u16).to_le_bytes());
    bytes.extend_from_slice(key);
    bytes.extend_from_slice(&(value.len() as u32).to_le_bytes());
    bytes.extend_from_slice(value);
    bytes.extend_from_slice(&(total as u32).to_le_bytes());
    bytes
}

fn build_archive(entries: &[(&[u8], &[u8])]) -> Vec<u8> {
    let mut records = Vec::new();
    let mut offsets = Vec::new();
    for (key, value) in entries {
        offsets.push((RECORDS_START + records.len()) as u64);
        records.extend(record(key, value));
    }

    let mut file = Vec::new();
    file.extend_from_slice(&NOFS_MAGIC);
    file.extend_from_slice(&0u64.to_le_bytes()); // fixed below
    file.extend_from_slice(&(INDEX_BYTES as u32).to_le_bytes());
    file.extend_from_slice(&0x1000u16.to_le_bytes());
    for (index, offset) in offsets.iter().enumerate() {
        file.extend_from_slice(&0u32.to_le_bytes());
        file.extend_from_slice(&offset.to_le_bytes());
        if index + 1 == offsets.len() {
            break;
        }
    }
    file.resize(INDEX_START + INDEX_BYTES - 4, 0);
    file.extend_from_slice(&(INDEX_BYTES as u32).to_le_bytes());
    file.extend_from_slice(&records);

    let length = file.len() as u64;
    file[8..16].copy_from_slice(&length.to_le_bytes());
    file
}

fn temp_file(name: &str, bytes: &[u8]) -> PathBuf {
    let path = std::env::temp_dir().join(format!(
        "vokaledit-synth-nofs-{name}-{}.nofs",
        std::process::id()
    ));
    std::fs::write(&path, bytes).expect("write archive");
    path
}

#[test]
fn magic_is_recognised() {
    assert!(is_nofs_container(&NOFS_MAGIC));
    assert!(!is_nofs_container(b"PK\x03\x04"));
    assert!(!is_nofs_container(b"short"));
}

#[test]
fn reads_records_and_values() {
    let bytes = build_archive(&[(b"info", br#"{"name":"Test"}"#), (b"art", b"img")]);
    let path = temp_file("ok", &bytes);
    let mut archive = NofsArchive::open(&path).expect("open");
    assert_eq!(archive.length, bytes.len() as u64);
    assert_eq!(archive.records.len(), 2);
    assert_eq!(archive.records[0].key, b"info");
    assert_eq!(archive.read(0, 1024).expect("read"), br#"{"name":"Test"}"#);
    assert_eq!(archive.read(1, 1024).expect("read"), b"img");
    std::fs::remove_file(&path).ok();
}

#[test]
fn a_bad_magic_is_refused() {
    let mut bytes = build_archive(&[(b"k", b"v")]);
    bytes[0] = 0;
    let path = temp_file("badmagic", &bytes);
    let error = match NofsArchive::open(&path) {
        Ok(_) => panic!("a bad magic must fail"),
        Err(error) => error,
    };
    assert!(error.message().contains("signature"), "{error}");
    std::fs::remove_file(&path).ok();
}

#[test]
fn a_length_mismatch_is_refused() {
    let mut bytes = build_archive(&[(b"k", b"v")]);
    let wrong = (bytes.len() as u64) + 10;
    bytes[8..16].copy_from_slice(&wrong.to_le_bytes());
    let path = temp_file("badlength", &bytes);
    let error = match NofsArchive::open(&path) {
        Ok(_) => panic!("a length mismatch must fail"),
        Err(error) => error,
    };
    assert!(error.message().contains("length"), "{error}");
    std::fs::remove_file(&path).ok();
}
