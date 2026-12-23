//! Safe C-ABI FFI surface exported by `xenon_core.dll` for UWP P/Invoke.
//!
//! Every returned non-null `*mut c_char` is allocated via `CString::into_raw` and
//! MUST be released by calling `xenon_core_free_string`. Entrypoints guard with
//! `catch_unwind` so debug/test builds never unwind across `extern "C"`.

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

fn guard_ffi<F: FnOnce() -> String>(f: F) -> *mut c_char {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(s) => into_c_string(s),
        Err(_) => into_c_string(r#"{"ok":false,"error":"Internal engine panic"}"#.to_string()),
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
            Err(err) => {
                json!({ "ok": false, "error": format!("Invalid UTF-8 request: {}", err) })
                    .to_string()
            }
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
