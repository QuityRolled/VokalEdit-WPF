use std::io::{Read, Seek, SeekFrom, Write};
use std::path::Path;

use crate::error::Result;

/// Writes 16-bit PCM mono WAV data.
pub fn write_mono_16(path: &Path, samples: &[f32], sample_rate: u32) -> Result<()> {
    if let Some(parent) = path.parent() {
        if !parent.as_os_str().is_empty() {
            std::fs::create_dir_all(parent)?;
        }
    }

    let mut file = std::fs::File::create(path)?;
    let data_bytes = (samples.len() as u32).saturating_mul(2);
    let byte_rate = sample_rate.saturating_mul(2);

    file.write_all(b"RIFF")?;
    file.write_all(&(36u32.saturating_add(data_bytes)).to_le_bytes())?;
    file.write_all(b"WAVE")?;
    file.write_all(b"fmt ")?;
    file.write_all(&16u32.to_le_bytes())?;
    file.write_all(&1u16.to_le_bytes())?; // PCM
    file.write_all(&1u16.to_le_bytes())?; // mono
    file.write_all(&sample_rate.to_le_bytes())?;
    file.write_all(&byte_rate.to_le_bytes())?;
    file.write_all(&2u16.to_le_bytes())?; // block align
    file.write_all(&16u16.to_le_bytes())?; // bits per sample
    file.write_all(b"data")?;
    file.write_all(&data_bytes.to_le_bytes())?;

    for sample in samples {
        let value = (sample.clamp(-1.0, 1.0) * 32767.0).round() as i16;
        file.write_all(&value.to_le_bytes())?;
    }

    file.flush()?;
    Ok(())
}

/// Reads the sample count back from a WAV file (used by the self-test path).
pub fn count_samples(path: &Path) -> Result<u32> {
    let mut file = std::fs::File::open(path)?;
    let mut header = [0u8; 44];
    file.read_exact(&mut header)?;
    if &header[0..4] != b"RIFF" || &header[8..12] != b"WAVE" {
        return Ok(0);
    }
    file.seek(SeekFrom::Start(40))?;
    let mut length = [0u8; 4];
    file.read_exact(&mut length)?;
    Ok(u32::from_le_bytes(length) / 2)
}
