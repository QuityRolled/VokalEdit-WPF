use std::fmt;

/// One error type for the whole library. The message is always readable and
/// safe to show in the app. No error crosses the C boundary as a panic.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SynthError {
    message: String,
}

impl SynthError {
    pub fn new(message: String) -> Self {
        Self { message }
    }

    pub fn message(&self) -> &str {
        &self.message
    }

    pub fn context(self, prefix: &str) -> Self {
        Self {
            message: format!("{prefix}: {}", self.message),
        }
    }
}

impl fmt::Display for SynthError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        formatter.write_str(&self.message)
    }
}

impl std::error::Error for SynthError {}

impl From<std::io::Error> for SynthError {
    fn from(error: std::io::Error) -> Self {
        Self::new(error.to_string())
    }
}

impl From<serde_json::Error> for SynthError {
    fn from(error: serde_json::Error) -> Self {
        Self::new(format!("JSON error: {error}"))
    }
}

impl From<std::string::FromUtf8Error> for SynthError {
    fn from(error: std::string::FromUtf8Error) -> Self {
        Self::new(format!("Text is not valid UTF-8: {error}"))
    }
}

pub type Result<T> = std::result::Result<T, SynthError>;
