//! Safe C-ABI FFI surface exported by `xenon_core.dll` for UWP P/Invoke.
//!
//! Every returned non-null `*mut c_char` is allocated via `CString::into_raw` and
//! MUST be released by calling `xenon_core_free_string`. Entrypoints guard with
//! `catch_unwind` (backed by `panic = "unwind"` in both debug and release profiles)
//! so a panic inside the Rust engine never unwinds across `extern "C"` or aborts
//! the host Xbox UWP process.

use std::any::Any;
use std::ffi::{CStr, CString};
use std::os::raw::c_char;
use std::panic::{catch_unwind, AssertUnwindSafe};

use serde_json::json;

use crate::{dispatch_command, run_health_check, CORE_VERSION};

fn into_c_string(s: String) -> *mut c_char {
    match CString::new(s) {
        Ok(cs) => cs.into_raw(),
        Err(_) => {
            let fallback = r#"{"ok":false,"error":"Response contained interior NUL byte"}"#;
            CString::new(fallback)
                .expect("static JSON has no NUL bytes")
                .into_raw()
        }
    }
}

fn format_panic_payload(payload: &(dyn Any + Send)) -> String {
    if let Some(msg) = payload.downcast_ref::<&str>() {
        format!("Internal engine panic: {}", msg)
    } else if let Some(msg) = payload.downcast_ref::<String>() {
        format!("Internal engine panic: {}", msg)
    } else {
        "Internal engine panic".to_string()
    }
}

fn guard_ffi<F: FnOnce() -> String>(f: F) -> *mut c_char {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(s) => into_c_string(s),
        Err(payload) => {
            let err_msg = format_panic_payload(payload.as_ref());
            into_c_string(json!({ "ok": false, "error": err_msg }).to_string())
        }
    }
}

/// Returns the semantic version string of `xenon_core`.
#[no_mangle]
pub extern "C" fn xenon_core_version() -> *mut c_char {
    guard_ffi(|| CORE_VERSION.to_string())
}

/// Executes internal self-tests across all subsystems and returns a JSON report.
#[no_mangle]
pub extern "C" fn xenon_core_health_check() -> *mut c_char {
    guard_ffi(|| run_health_check().to_string())
}

/// Dispatches a UTF-8 JSON command request and returns a UTF-8 JSON response.
///
/// # Safety
/// If `request_ptr` is non-null, it must point to a valid NUL-terminated C string
/// alive for the duration of this call.
#[no_mangle]
pub unsafe extern "C" fn xenon_core_dispatch_json(request_ptr: *const c_char) -> *mut c_char {
    guard_ffi(|| {
        if request_ptr.is_null() {
            return json!({
                "ok": false,
                "error": "Null request pointer passed to xenon_core_dispatch_json"
            })
            .to_string();
        }
        let c_str = CStr::from_ptr(request_ptr);
        match c_str.to_str() {
            Ok(utf8) => dispatch_command(utf8),
            Err(err) => json!({ "ok": false, "error": format!("Invalid UTF-8 request: {}", err) })
                .to_string(),
        }
    })
}

/// Frees a string previously returned by any `xenon_core_*` function.
///
/// # Safety
/// `ptr` must be null or a pointer previously returned by `xenon_core_*` that has
/// not already been freed.
#[no_mangle]
pub unsafe extern "C" fn xenon_core_free_string(ptr: *mut c_char) {
    if !ptr.is_null() {
        let _ = CString::from_raw(ptr);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr;

    unsafe fn take_c_string(ptr: *mut c_char) -> String {
        assert!(!ptr.is_null());
        let s = CStr::from_ptr(ptr).to_string_lossy().into_owned();
        xenon_core_free_string(ptr);
        s
    }

    #[test]
    fn guard_ffi_catches_panic_and_returns_error_json() {
        let raw_ptr = guard_ffi(|| panic!("simulated core fault"));
        let text = unsafe { take_c_string(raw_ptr) };
        let parsed: serde_json::Value = serde_json::from_str(&text).expect("valid error JSON");
        assert_eq!(parsed["ok"], false);
        assert!(parsed["error"]
            .as_str()
            .unwrap()
            .contains("simulated core fault"));
    }

    #[test]
    fn dispatch_null_pointer_returns_structured_error() {
        let raw_ptr = unsafe { xenon_core_dispatch_json(ptr::null()) };
        let text = unsafe { take_c_string(raw_ptr) };
        let parsed: serde_json::Value = serde_json::from_str(&text).expect("valid JSON");
        assert_eq!(parsed["ok"], false);
        assert!(parsed["error"].as_str().unwrap().contains("Null"));
    }

    #[test]
    fn into_c_string_sanitizes_interior_nul() {
        let raw_ptr = into_c_string("bad\0string".to_string());
        let text = unsafe { take_c_string(raw_ptr) };
        let parsed: serde_json::Value = serde_json::from_str(&text).expect("valid JSON");
        assert_eq!(parsed["ok"], false);
    }
}
