use xenon_core::dispatch_command;

#[test]
fn dispatch_health_check_succeeds() {
    let raw = dispatch_command(r#"{"command":"health_check","payload":{}}"#);
    let parsed: serde_json::Value = serde_json::from_str(&raw).expect("valid json");
    assert_eq!(parsed["ok"], true, "health check failed: {}", parsed);
    assert_eq!(parsed["checks"].as_array().unwrap().len(), 7);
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

    let term_raw = dispatch_command(
        r#"{"command":"terminal.exec","payload":{"line":"project info","state":{"cwd":"/live","project_name":"LiveApp","branch":"dev","entries":[]}}}"#,
    );
    let term_val: serde_json::Value = serde_json::from_str(&term_raw).expect("valid json");
    assert_eq!(term_val["ok"], true);
    assert_eq!(term_val["result"]["internal"], true);
    assert!(term_val["result"]["output"]
        .as_str()
        .unwrap()
        .contains("LiveApp"));
}

#[test]
fn dispatch_templates_and_syntax_utf16() {
    let list_raw = dispatch_command(r#"{"command":"templates.list","payload":{}}"#);
    let list_val: serde_json::Value = serde_json::from_str(&list_raw).expect("valid json");
    assert_eq!(list_val["ok"], true);
    assert_eq!(list_val["templates"].as_array().unwrap().len(), 5);

    let gen_raw = dispatch_command(
        r#"{"command":"templates.generate","payload":{"template_id":"rust-crate","project_name":"Demo"}}"#,
    );
    let gen_val: serde_json::Value = serde_json::from_str(&gen_raw).expect("valid json");
    assert_eq!(gen_val["ok"], true);

    let tok_raw = dispatch_command(
        r#"{"command":"tokenize","payload":{"language":"rust","source":"let é = 1;"}}"#,
    );
    let tok_val: serde_json::Value = serde_json::from_str(&tok_raw).expect("valid json");
    assert_eq!(tok_val["ok"], true);
    assert!(tok_val["tokens"][0]["utf16_len"].is_u64());

    let neo_raw =
        dispatch_command(r#"{"command":"terminal.exec","payload":{"line":"neofetch"}}"#);
    let neo_val: serde_json::Value = serde_json::from_str(&neo_raw).expect("valid json");
    assert_eq!(neo_val["ok"], true);
    assert_eq!(
        neo_val["result"]["styled_lines"].as_array().unwrap().len(),
        9
    );
}

#[test]
fn dispatch_handles_invalid_json_gracefully() {
    let raw = dispatch_command("{not-json");
    let parsed: serde_json::Value = serde_json::from_str(&raw).expect("valid json");
    assert_eq!(parsed["ok"], false);
}
