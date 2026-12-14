//! The tiny C ABI. The C# side sees only `char*` and JSON text.

use std::ffi::{c_char, CStr, CString};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::OnceLock;

use crate::render::{error_json, render_json, VERSION};

static VERSION_C: OnceLock<CString> = OnceLock::new();

/// Returns the library version as a NUL-terminated string. The pointer stays
/// valid for the life of the process and must not be freed.
#[no_mangle]
pub extern "C" fn vokaledit_synth_version() -> *const c_char {
    let version = VERSION_C.get_or_init(|| {
        CString::new(format!("vokaledit_synth {VERSION}"))
            .unwrap_or_else(|_| CString::new("vokaledit_synth").expect("static text"))
    });
    version.as_ptr()
}

/// Renders one JSON request. The returned string must be released with
/// `vokaledit_synth_free_string`. Errors are JSON with `ok: false`.
///
/// # Safety
/// `request_json` must be NUL-terminated UTF-8 text, or NULL.
#[no_mangle]
pub unsafe extern "C" fn vokaledit_synth_render(request_json: *const c_char) -> *mut c_char {
    let text = if request_json.is_null() {
        None
    } else {
        // SAFETY: the caller promises a NUL-terminated string.
        unsafe { CStr::from_ptr(request_json) }.to_str().ok()
    };

    let response = match text {
        Some(text) => catch_unwind(AssertUnwindSafe(|| render_json(text)))
            .unwrap_or_else(|_| error_json("The synthesis library hit an internal error.")),
        None => error_json("The render request was NULL or not valid UTF-8."),
    };

    to_c_string(response)
}

/// Releases a string returned by `vokaledit_synth_render`.
///
/// # Safety
/// `text` must come from `vokaledit_synth_render` and must be freed once.
#[no_mangle]
pub unsafe extern "C" fn vokaledit_synth_free_string(text: *mut c_char) {
    if text.is_null() {
        return;
    }
    // SAFETY: the pointer came from CString::into_raw in this module.
    drop(unsafe { CString::from_raw(text) });
}

fn to_c_string(text: String) -> *mut c_char {
    let sanitized: String = text.chars().filter(|c| *c != '\0').collect();
    CString::new(sanitized)
        .unwrap_or_else(|_| CString::new("{\"ok\":false,\"error\":\"encoding error\"}").expect("static"))
        .into_raw()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn read_and_free(pointer: *mut c_char) -> String {
        assert!(!pointer.is_null());
        // SAFETY: the pointer comes from vokaledit_synth_render.
        let text = unsafe { CStr::from_ptr(pointer) }
            .to_string_lossy()
            .to_string();
        // SAFETY: freed once, as the C side would.
        unsafe { vokaledit_synth_free_string(pointer) };
        text
    }

    #[test]
    fn version_is_text() {
        let pointer = vokaledit_synth_version();
        assert!(!pointer.is_null());
        let text = unsafe { CStr::from_ptr(pointer) }.to_string_lossy();
        assert!(text.starts_with("vokaledit_synth "));
    }

    #[test]
    fn a_null_request_returns_error_json() {
        let text = read_and_free(unsafe { vokaledit_synth_render(std::ptr::null()) });
        assert!(text.contains("\"ok\":false"));
        assert!(text.contains("NULL"));
    }

    #[test]
    fn bad_json_returns_error_json_without_panicking() {
        let request = CString::new("{\"output_path\":").expect("request");
        let text = read_and_free(unsafe { vokaledit_synth_render(request.as_ptr()) });
        assert!(text.contains("\"ok\":false"));
        assert!(text.contains("Invalid render request JSON"));
    }

    #[test]
    fn freeing_null_is_safe() {
        unsafe { vokaledit_synth_free_string(std::ptr::null_mut()) };
    }
}
