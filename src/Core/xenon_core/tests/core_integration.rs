use xenon_core::dispatch_command;

#[test]
fn dispatch_health_check_succeeds() {
    let raw = dispatch_command(r#"{"command":"health_check","payload":{}}"#);
    let parsed: serde_json::Value = serde_json::from_str(&raw).expect("valid json");
    assert_eq!(parsed["ok"], true, "health check failed: {}", parsed);
    assert_eq!(parsed["checks"].as_array().unwrap().len(), 6);
}

#[test]
fn dispatch_diff_and_terminal_commands() {
    let diff_raw = dispatch_command(
        r#"{"command":"diff","payload":{"old":"a\nb\n","new":"a\nc\n","context_lines":1}}"#,
    );
    let diff_val: serde_json::Value = serde_json::from_str(&diff_raw).expect("valid json");
    assert_eq!(diff_val["ok"], true);
    assert_eq!(diff_val["result"]["stats"]["added"], 1);
    assert_eq!(diff_val["result"]["stats"]["removed"], 1);

    let term_raw =
        dispatch_command(r#"{"command":"terminal.exec","payload":{"line":"project info"}}"#);
    let term_val: serde_json::Value = serde_json::from_str(&term_raw).expect("valid json");
    assert_eq!(term_val["ok"], true);
    assert_eq!(term_val["result"]["internal"], true);
}

#[test]
fn dispatch_handles_invalid_json_gracefully() {
    let raw = dispatch_command("{not-json");
    let parsed: serde_json::Value = serde_json::from_str(&raw).expect("valid json");
    assert_eq!(parsed["ok"], false);
}
