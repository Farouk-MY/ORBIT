use serde::{Deserialize, Serialize};
use std::time::{Duration, Instant};

#[cfg(windows)]
use windows::{
    core::PCWSTR,
    Win32::{
        Foundation::{CloseHandle, LocalFree, HANDLE, HLOCAL, INVALID_HANDLE_VALUE},
        Security::{
            Authorization::ConvertSidToStringSidW, GetTokenInformation, TokenUser, TOKEN_QUERY,
            TOKEN_USER,
        },
        Storage::FileSystem::{
            CreateFileW, FlushFileBuffers, ReadFile, WriteFile, FILE_ATTRIBUTE_NORMAL,
            FILE_GENERIC_READ, FILE_GENERIC_WRITE, FILE_SHARE_NONE, OPEN_EXISTING,
            SECURITY_IDENTIFICATION, SECURITY_SQOS_PRESENT,
        },
        System::{
            Pipes::{PeekNamedPipe, WaitNamedPipeW},
            Threading::{GetCurrentProcess, OpenProcessToken},
        },
    },
};

use crate::lifecycle::now_utc_ms;

pub const IPC_SCHEMA_VERSION: &str = "orbit.ipc.v1";
pub const MAX_IPC_FRAME_BYTES: usize = 65_536;
pub const IPC_IO_TIMEOUT_MS: u64 = 2_000;

/// Strict allowlist of non-authoritative user-interface intents (Part M3).
/// Authoritative commands (`ApproveR3`, `ForceAuthorizeAction`, `BypassBroker`, `OverridePolicy`)
/// deliberately DO NOT EXIST in this enum and cannot be constructed by the UI or Rust shell.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub enum ShellUserIntent {
    Ping,
    GetCoreStatus,
    OpenMissionControl,
    SetGamingMode { enabled: bool },
    SetCapsuleVisibility { visible: bool, collapsed: bool },
    VoiceInputRequested { requested: bool },
}

impl ShellUserIntent {
    pub fn intent_type_name(&self) -> &'static str {
        match self {
            Self::Ping => "Ping",
            Self::GetCoreStatus => "GetCoreStatus",
            Self::OpenMissionControl => "OpenMissionControl",
            Self::SetGamingMode { .. } => "SetGamingMode",
            Self::SetCapsuleVisibility { .. } => "SetCapsuleVisibility",
            Self::VoiceInputRequested { .. } => "VoiceInputRequested",
        }
    }

    pub fn payload_value(&self) -> serde_json::Value {
        match self {
            Self::Ping | Self::GetCoreStatus | Self::OpenMissionControl => serde_json::json!({}),
            Self::SetGamingMode { enabled } => serde_json::json!({ "enabled": enabled }),
            Self::SetCapsuleVisibility { visible, collapsed } => {
                serde_json::json!({ "visible": visible, "collapsed": collapsed })
            }
            Self::VoiceInputRequested { requested } => {
                serde_json::json!({ "requested": requested })
            }
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct OrbitIpcEnvelope {
    pub schema_version: String,
    pub message_id: String,
    pub timestamp_utc_ms: u128,
    pub kind: String, // "intent" | "ack" | "rejection" | "status"
    #[serde(rename = "type")]
    pub message_type: String,
    pub payload: serde_json::Value,
}

impl OrbitIpcEnvelope {
    pub fn from_intent(seq: u64, intent: &ShellUserIntent) -> Self {
        Self {
            schema_version: String::from(IPC_SCHEMA_VERSION),
            message_id: format!("shell-{}-{}", std::process::id(), seq),
            timestamp_utc_ms: now_utc_ms(),
            kind: String::from("intent"),
            message_type: String::from(intent.intent_type_name()),
            payload: intent.payload_value(),
        }
    }
}

/// Encodes an `OrbitIpcEnvelope` into a 4-byte little-endian `uint32` length-prefixed UTF-8 frame.
pub fn encode_length_prefixed_frame(env: &OrbitIpcEnvelope) -> Result<Vec<u8>, String> {
    let json_bytes = serde_json::to_vec(env).map_err(|e| format!("JSON encode error: {}", e))?;
    if json_bytes.is_empty() || json_bytes.len() > MAX_IPC_FRAME_BYTES {
        return Err(format!(
            "ERR_IPC_FRAME_SIZE: frame length {} violates 1..={} bounds",
            json_bytes.len(),
            MAX_IPC_FRAME_BYTES
        ));
    }
    let len_u32 = json_bytes.len() as u32;
    let mut frame = Vec::with_capacity(4 + json_bytes.len());
    frame.extend_from_slice(&len_u32.to_le_bytes());
    frame.extend_from_slice(&json_bytes);
    Ok(frame)
}

/// Decodes and validates a raw UTF-8 JSON frame payload from the `.NET 10` Core host.
pub fn decode_and_validate_payload(json_bytes: &[u8]) -> Result<OrbitIpcEnvelope, String> {
    if json_bytes.is_empty() || json_bytes.len() > MAX_IPC_FRAME_BYTES {
        return Err(format!(
            "ERR_IPC_FRAME_SIZE: payload length {} out of bounds",
            json_bytes.len()
        ));
    }
    let env: OrbitIpcEnvelope = serde_json::from_slice(json_bytes)
        .map_err(|e| format!("ERR_IPC_MALFORMED_JSON: {}", e))?;
    if env.schema_version != IPC_SCHEMA_VERSION {
        return Err(format!(
            "ERR_IPC_SCHEMA_MISMATCH: expected '{}', got '{}'",
            IPC_SCHEMA_VERSION, env.schema_version
        ));
    }
    if !matches!(env.kind.as_str(), "ack" | "rejection" | "status") {
        return Err(format!("ERR_IPC_UNEXPECTED_KIND: '{}'", env.kind));
    }
    Ok(env)
}

/// Queries the current Windows process user's SID string (e.g. `S-1-5-21-...`) to form the
/// user-scoped local Named Pipe endpoint `\\.\pipe\Orbit.Core.P007.v1.<UserSid>`.
#[cfg(windows)]
pub fn current_user_sid_string() -> Result<String, String> {
    unsafe {
        let mut token = HANDLE::default();
        OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token)
            .map_err(|e| format!("OpenProcessToken failed: {}", e))?;

        let mut needed = 0u32;
        let _ = GetTokenInformation(token, TokenUser, None, 0, &mut needed);
        if needed == 0 {
            let _ = CloseHandle(token);
            return Err(String::from("GetTokenInformation returned 0 buffer size"));
        }

        let mut buffer = vec![0u8; needed as usize];
        let info_res = GetTokenInformation(
            token,
            TokenUser,
            Some(buffer.as_mut_ptr() as *mut core::ffi::c_void),
            needed,
            &mut needed,
        );
        let _ = CloseHandle(token);
        info_res.map_err(|e| format!("GetTokenInformation(TokenUser) failed: {}", e))?;

        let token_user = &*(buffer.as_ptr() as *const TOKEN_USER);
        let mut wide_sid = windows::core::PWSTR::null();
        ConvertSidToStringSidW(token_user.User.Sid, &mut wide_sid)
            .map_err(|e| format!("ConvertSidToStringSidW failed: {}", e))?;

        let sid_str = wide_sid
            .to_string()
            .map_err(|e| format!("Invalid UTF-16 SID: {}", e));
        let _ = LocalFree(Some(HLOCAL(wide_sid.0 as *mut core::ffi::c_void)));
        sid_str
    }
}

#[cfg(windows)]
pub fn default_pipe_full_path() -> String {
    match current_user_sid_string() {
        Ok(sid) => format!(r"\\.\pipe\Orbit.Core.P007.v1.{}", sid),
        Err(_) => String::from(r"\\.\pipe\Orbit.Core.P007.v1.LocalUser"),
    }
}

/// Sends a single bounded-timeout intent over the local Windows Named Pipe to the `.NET 10` Core
/// stub and reads back the validated response envelope (`ack`, `status`, or `rejection`).
/// Uses `SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION` so a peer can never impersonate the client.
#[cfg(windows)]
pub fn send_intent_roundtrip(
    pipe_full_path: &str,
    seq: u64,
    intent: &ShellUserIntent,
) -> Result<(OrbitIpcEnvelope, f64), String> {
    let req_env = OrbitIpcEnvelope::from_intent(seq, intent);
    let frame = encode_length_prefixed_frame(&req_env)?;

    let mut wide_path: Vec<u16> = pipe_full_path.encode_utf16().collect();
    wide_path.push(0);

    let t0 = Instant::now();
    unsafe {
        let _ = WaitNamedPipeW(PCWSTR(wide_path.as_ptr()), 250);

        let flags = FILE_ATTRIBUTE_NORMAL | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION;
        let handle = CreateFileW(
            PCWSTR(wide_path.as_ptr()),
            FILE_GENERIC_READ.0 | FILE_GENERIC_WRITE.0,
            FILE_SHARE_NONE,
            None,
            OPEN_EXISTING,
            flags,
            None,
        )
        .map_err(|e| format!("Pipe offline or busy ({})", e))?;

        if handle == INVALID_HANDLE_VALUE || handle.0.is_null() {
            return Err(String::from("INVALID_HANDLE_VALUE opening pipe"));
        }

        let io_result = (|| -> Result<OrbitIpcEnvelope, String> {
            let mut written_total = 0usize;
            while written_total < frame.len() {
                let mut chunk_written = 0u32;
                WriteFile(
                    handle,
                    Some(&frame[written_total..]),
                    Some(&mut chunk_written),
                    None,
                )
                .map_err(|e| format!("WriteFile failed: {}", e))?;
                if chunk_written == 0 {
                    return Err(String::from("WriteFile wrote 0 bytes"));
                }
                written_total += chunk_written as usize;
            }
            let _ = FlushFileBuffers(handle);

            let deadline = Instant::now() + Duration::from_millis(IPC_IO_TIMEOUT_MS);
            let mut len_buf = [0u8; 4];
            read_exact_with_timeout(handle, &mut len_buf, deadline)?;
            let resp_len = u32::from_le_bytes(len_buf) as usize;
            if resp_len == 0 || resp_len > MAX_IPC_FRAME_BYTES {
                return Err(format!(
                    "ERR_IPC_RESPONSE_SIZE: server declared invalid frame length {}",
                    resp_len
                ));
            }

            let mut payload_buf = vec![0u8; resp_len];
            read_exact_with_timeout(handle, &mut payload_buf, deadline)?;
            decode_and_validate_payload(&payload_buf)
        })();

        let _ = CloseHandle(handle);
        let env = io_result?;
        let rtt_ms = (t0.elapsed().as_secs_f64() * 1000.0 * 1000.0).round() / 1000.0;
        Ok((env, rtt_ms))
    }
}

#[cfg(windows)]
unsafe fn read_exact_with_timeout(
    handle: HANDLE,
    buf: &mut [u8],
    deadline: Instant,
) -> Result<(), String> {
    let mut offset = 0usize;
    while offset < buf.len() {
        if Instant::now() >= deadline {
            return Err(format!(
                "ERR_IPC_TIMEOUT: pipe read exceeded {} ms",
                IPC_IO_TIMEOUT_MS
            ));
        }
        let mut avail = 0u32;
        unsafe {
            PeekNamedPipe(handle, None, 0, None, Some(&mut avail), None)
                .map_err(|e| format!("PeekNamedPipe disconnected: {}", e))?;
        }
        if avail == 0 {
            std::thread::sleep(Duration::from_millis(4));
            continue;
        }
        let mut got = 0u32;
        unsafe {
            ReadFile(handle, Some(&mut buf[offset..]), Some(&mut got), None)
                .map_err(|e| format!("ReadFile failed: {}", e))?;
        }
        if got == 0 {
            return Err(String::from("Pipe closed during ReadFile"));
        }
        offset += got as usize;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn p007_ipc_frame_codec_enforces_schema_and_bounds() {
        let env = OrbitIpcEnvelope::from_intent(1, &ShellUserIntent::SetGamingMode { enabled: true });
        let frame = encode_length_prefixed_frame(&env).unwrap();
        let len = u32::from_le_bytes([frame[0], frame[1], frame[2], frame[3]]) as usize;
        assert_eq!(len, frame.len() - 4);

        let ack = serde_json::json!({
            "schema_version": "orbit.ipc.v1",
            "message_id": "core-1",
            "timestamp_utc_ms": 1700000000000u64,
            "kind": "ack",
            "type": "SetGamingModeAck",
            "payload": { "accepted": true }
        });
        let decoded = decode_and_validate_payload(&serde_json::to_vec(&ack).unwrap()).unwrap();
        assert_eq!(decoded.kind, "ack");

        // Wrong schema version rejected
        let bad_schema = serde_json::json!({
            "schema_version": "orbit.ipc.v0",
            "message_id": "core-2",
            "timestamp_utc_ms": 1,
            "kind": "ack",
            "type": "PingAck",
            "payload": {}
        });
        assert!(decode_and_validate_payload(&serde_json::to_vec(&bad_schema).unwrap()).is_err());

        // Oversized > 64 KiB payload rejected
        let huge = vec![b'a'; MAX_IPC_FRAME_BYTES + 1];
        assert!(decode_and_validate_payload(&huge).is_err());
    }
}
