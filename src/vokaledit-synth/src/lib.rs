//! VokalEdit synthesis library.
//!
//! The voice bank handling, the `.nofs` container reader and the phoneme
//! folder detection come from RynthVX (MIT, https://github.com/ItsPoofy/rynthvx).
//! See `LICENSE-RYNTHVX` and the header of each ported module.
//!
//! Scope of this build: bank loading, the four-model hash resolution, phoneme
//! data detection, score/tempo parsing and a wav writer behind the C ABI.
//! The neural stage (duration, f0, acoustic, vocoder inference) is the next
//! piece; until it lands, a render writes silence, and a bank whose models are
//! missing returns a clear error naming the missing model.

pub mod bank;
pub mod error;
pub mod ffi;
pub mod nofs;
pub mod phonemes;
pub mod render;
pub mod wav;

pub use error::{Result, SynthError};
pub use render::{error_json, render, render_json, RenderRequest, RenderResponse, Score};

/// Returns the library version string, for logs and the Settings page.
pub fn version() -> &'static str {
    render::VERSION
}
