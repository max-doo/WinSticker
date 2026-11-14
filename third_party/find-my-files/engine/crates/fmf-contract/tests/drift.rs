//! Check the managed client against the native service registration and protocol pins.

use fmf_contract::versions::{PIPE_NAME_SHORT, PROTOCOL_VERSION, SERVICE_NAME};

#[test]
fn winsticker_client_matches_the_service_contract() {
    let client = include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../../../../../src/WinSticker/Services/LocalSearchPipe.cs"
    ));
    assert!(client.contains(&format!("const int ProtocolVersion = {PROTOCOL_VERSION};")));
    assert!(client.contains(&format!("const string PipeName = \"{PIPE_NAME_SHORT}\";")));
    assert!(client.contains(&format!("const string ServiceName = \"{SERVICE_NAME}\";")));
}
