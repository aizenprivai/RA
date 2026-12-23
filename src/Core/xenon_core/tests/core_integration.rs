use xenon_core::dispatch_command;

#[test]
fn dispatch_health_check_succeeds() {
    let raw = dispatch_command(r#"{"command":"health_check","payload":{}}"#);
    let parsed: serde_json::Value = serde_json::from_str(&raw).expect("valid json");
    assert_eq!(parsed["ok"], true, "health check failed: {}", parsed);
    assert_eq!(parsed["checks"].as_array().unwrap().len(), 11);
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
fn dispatch_templates_syntax_symbols_and_suggest() {
    let list_raw = dispatch_command(r#"{"command":"templates.list","payload":{}}"#);
    let list_val: serde_json::Value = serde_json::from_str(&list_raw).expect("valid json");
    assert_eq!(list_val["ok"], true);
    assert_eq!(list_val["templates"].as_array().unwrap().len(), 5);

    let sym_raw = dispatch_command(
        r#"{"command":"symbols.extract","payload":{"language":"rust","source":"pub fn hello() {}\n"}}"#,
    );
    let sym_val: serde_json::Value = serde_json::from_str(&sym_raw).expect("valid json");
    assert_eq!(sym_val["ok"], true);
    assert_eq!(sym_val["symbols"][0]["name"], "hello");

    let sugg_raw =
        dispatch_command(r#"{"command":"terminal.suggest","payload":{"prefix":"neo","limit":5}}"#);
    let sugg_val: serde_json::Value = serde_json::from_str(&sugg_raw).expect("valid json");
    assert_eq!(sugg_val["ok"], true);
    assert_eq!(sugg_val["suggestions"][0]["text"], "neofetch");

    let neo_raw = dispatch_command(r#"{"command":"terminal.exec","payload":{"line":"neofetch"}}"#);
    let neo_val: serde_json::Value = serde_json::from_str(&neo_raw).expect("valid json");
    assert_eq!(neo_val["ok"], true);
    assert_eq!(
        neo_val["result"]["styled_lines"].as_array().unwrap().len(),
        9
    );
}

#[test]
fn dispatch_orchestration_tasks_and_prompts() {
    let _ = dispatch_command(r#"{"command":"orchestration.reset","payload":{}}"#);
    let t_raw = dispatch_command(
        r#"{"command":"tasks.create","payload":{"id":"t1","title":"Plan","assigned_agent":"architect"}}"#,
    );
    let t_val: serde_json::Value = serde_json::from_str(&t_raw).expect("valid json");
    assert_eq!(t_val["ok"], true);

    let p_raw = dispatch_command(
        r#"{"command":"prompts.render","payload":{"id":"review-diff","variables":{"file":"a.rs"}}}"#,
    );
    let p_val: serde_json::Value = serde_json::from_str(&p_raw).expect("valid json");
    assert_eq!(p_val["ok"], true);
    assert!(p_val["rendered"].as_str().unwrap().contains("a.rs"));
}

#[test]
fn dispatch_handles_invalid_json_gracefully() {
    let raw = dispatch_command("{not-json");
    let parsed: serde_json::Value = serde_json::from_str(&raw).expect("valid json");
    assert_eq!(parsed["ok"], false);
}

#[test]
fn dispatch_permission_postures_and_reset() {
    let _ = dispatch_command(r#"{"command":"orchestration.reset","payload":{}}"#);

    let ro =
        dispatch_command(r#"{"command":"permissions.posture","payload":{"posture":"readonly"}}"#);
    let ro_val: serde_json::Value = serde_json::from_str(&ro).expect("valid json");
    assert_eq!(ro_val["ok"], true);

    let chk_ro = dispatch_command(
        r#"{"command":"permissions.check","payload":{"kind":"modify_file","target":"src/lib.rs"}}"#,
    );
    let chk_ro_val: serde_json::Value = serde_json::from_str(&chk_ro).expect("valid json");
    assert_eq!(chk_ro_val["decision"], "deny");

    let ask = dispatch_command(r#"{"command":"permissions.posture","payload":{"posture":"ask"}}"#);
    let ask_val: serde_json::Value = serde_json::from_str(&ask).expect("valid json");
    assert_eq!(ask_val["ok"], true);

    let chk_ask = dispatch_command(
        r#"{"command":"permissions.check","payload":{"kind":"modify_file","target":"src/lib.rs"}}"#,
    );
    let chk_ask_val: serde_json::Value = serde_json::from_str(&chk_ask).expect("valid json");
    assert_eq!(chk_ask_val["decision"], "require_approval");

    let sess =
        dispatch_command(r#"{"command":"permissions.posture","payload":{"posture":"session"}}"#);
    let sess_val: serde_json::Value = serde_json::from_str(&sess).expect("valid json");
    assert_eq!(sess_val["ok"], true);

    let chk_sess = dispatch_command(
        r#"{"command":"permissions.check","payload":{"kind":"modify_file","target":"src/lib.rs"}}"#,
    );
    let chk_sess_val: serde_json::Value = serde_json::from_str(&chk_sess).expect("valid json");
    assert_eq!(chk_sess_val["decision"], "allow");

    let rst =
        dispatch_command(r#"{"command":"permissions.reset","payload":{"kind":"modify_file"}}"#);
    let rst_val: serde_json::Value = serde_json::from_str(&rst).expect("valid json");
    assert_eq!(rst_val["ok"], true);

    let chk_rst = dispatch_command(
        r#"{"command":"permissions.check","payload":{"kind":"modify_file","target":"src/lib.rs"}}"#,
    );
    let chk_rst_val: serde_json::Value = serde_json::from_str(&chk_rst).expect("valid json");
    assert_eq!(chk_rst_val["decision"], "require_approval");
}

#[test]
fn dispatch_gguf_inspect_header() {
    // Minimal valid GGUF v3 header (magic="GGUF", version=3, tensors=0, kvs=0) -> 24 bytes base64:
    // 47 47 55 46 03 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
    let req = r#"{"command":"gguf.inspect_header","payload":{"header_base64":"R0dVRgMAAAAAAAAAAAAAAAAAAAAAAAAA","file_size_bytes":1073741824,"target_ctx":4096}}"#;
    let raw = dispatch_command(req);
    let parsed: serde_json::Value = serde_json::from_str(&raw).expect("valid json");
    assert_eq!(parsed["ok"], true, "gguf inspect failed: {}", parsed);
    assert_eq!(parsed["report"]["version"], 3);
    assert_eq!(parsed["report"]["fits_xbox_game_mode"], true);
    assert_eq!(parsed["report"]["fits_xbox_app_mode"], false);
}
