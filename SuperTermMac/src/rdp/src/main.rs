use std::io::{self, BufRead, Read, Write};
use std::sync::{Arc, Mutex, mpsc};
use std::time::Duration;

use ironrdp::client::config::{ClipboardType, ConfigBuilder, Destination};
use ironrdp::client::output_channel::output_channel;
use ironrdp::client::rdp::{RdpClient, RdpInputEvent, RdpInputSender, RdpOutputEvent};
use ironrdp::input::{Database, MouseButton, MousePosition, Operation, WheelRotations};
use ironrdp::pdu::rdp::capability_sets::MajorPlatformType;
use serde::Deserialize;
use sha2::{Digest, Sha256};

mod clipboard;
use clipboard::TextClipboard;

#[derive(Deserialize)]
struct Start {
    host: String,
    port: u16,
    username: String,
    password: String,
    domain: String,
    width: u16,
    height: u16,
}

#[derive(Deserialize)]
#[serde(tag = "type", rename_all = "snake_case")]
enum Input {
    Trust { accept: bool },
    Key { scan: u16, down: bool },
    Pointer { x: u16, y: u16, button: Option<u8>, down: bool },
    Wheel { x: u16, y: u16, delta: i16, vertical: bool },
    Paste { value: String },
    Copy { cut: bool },
    Resize { width: u16, height: u16 },
    Release,
    Close,
}

fn write_packet(output: &mut impl Write, kind: u8, body: &[u8]) -> io::Result<()> {
    output.write_all(&[kind])?;
    output.write_all(&(body.len() as u32).to_le_bytes())?;
    output.write_all(body)?;
    output.flush()
}

fn report(kind: u8, text: &str) -> io::Result<()> {
    write_packet(&mut io::stdout().lock(), kind, text.as_bytes())
}

fn send(sender: &RdpInputSender, mut event: RdpInputEvent) -> bool {
    for _ in 0..1000 {
        match sender.try_send(event) {
            Ok(()) => return true,
            Err(tokio::sync::mpsc::error::TrySendError::Full(pending)) => {
                event = pending;
                std::thread::sleep(Duration::from_millis(2));
            }
            Err(tokio::sync::mpsc::error::TrySendError::Closed(_)) => return false,
        }
    }
    sender.request_close();
    false
}

#[tokio::main]
async fn main() {
    if let Err(error) = run().await {
        let _ = report(4, &format!("{error:#}"));
    }
}

async fn run() -> anyhow::Result<()> {
    let input = io::stdin();
    let mut input = input.lock();
    let mut line = String::new();
    input.by_ref().take(16_384).read_line(&mut line)?;
    let start: Start = serde_json::from_str(&line)?;
    drop(input);

    let (trust_send, trust_receive) = mpsc::sync_channel(1);
    let trust_receive = Mutex::new(trust_receive);
    let certificate = Arc::new(move |der: &[u8], name: &str, reason: &str| {
        let Ok(answer) = trust_receive.lock() else { return false; };
        let digest = Sha256::digest(der);
        if report(5, &format!("{name}\nSHA-256 {digest:x}\n{reason}")).is_err() {
            return false;
        }
        answer.recv_timeout(Duration::from_secs(90)).unwrap_or(false)
    });

    let mut config = ConfigBuilder::new()
        .with_destination(Destination::from_parts(start.host, start.port))
        .with_username(start.username)
        .with_password(start.password)
        .with_desktop_width(start.width.clamp(320, 4096))
        .with_desktop_height(start.height.clamp(240, 2160))
        .with_client_build(1)
        .with_client_dir("/Applications/SuperTerm.app")
        .with_client_name("SuperTerm")
        .with_platform(MajorPlatformType::MACINTOSH)
        .with_credssp(true)
        .with_tls(true)
        .with_autologon(true)
        .with_clipboard(ClipboardType::Enable)
        .with_server_pointer(true)
        .with_pointer_software_rendering(true)
        .with_certificate_validation(ironrdp_tls::CertificateValidation::Strict)
        .with_certificate_validation_callback(certificate);
    if !start.domain.is_empty() {
        config = config.with_domain(start.domain);
    }
    let (events, mut output) = output_channel(32);
    let clipboard = TextClipboard::default();
    let client = RdpClient::new(config.build()?, events)
        .with_cliprdr_backend_factory(Box::new(clipboard.clone()));
    let sender = client.input_sender();
    clipboard.attach(sender.clone());
    std::thread::spawn(move || {
        let mut keyboard = Database::new();
        for line in io::stdin().lock().lines().map_while(Result::ok) {
            let Ok(command) = serde_json::from_str::<Input>(&line) else { continue; };
            let mut operations = Vec::new();
            let event = match command {
                Input::Trust { accept } => {
                    let _ = trust_send.try_send(accept);
                    continue;
                }
                Input::Close => {
                    sender.request_close();
                    return;
                }
                Input::Release => RdpInputEvent::FastPath(keyboard.release_all()),
                Input::Resize { width, height } => RdpInputEvent::Resize {
                    width: width.clamp(320, 4096),
                    height: height.clamp(240, 2160),
                    scale_factor: 100,
                    physical_size: None,
                },
                Input::Key { scan, down } => RdpInputEvent::FastPath(keyboard.apply([if down {
                    Operation::KeyPressed(scan.into())
                } else {
                    Operation::KeyReleased(scan.into())
                }])),
                Input::Pointer { x, y, button, down } => {
                    operations.push(Operation::MouseMove(MousePosition { x, y }));
                    if let Some(button) = button.and_then(MouseButton::from_web_button) {
                        operations.push(if down { Operation::MouseButtonPressed(button) } else { Operation::MouseButtonReleased(button) });
                    }
                    RdpInputEvent::FastPath(keyboard.apply(operations))
                }
                Input::Wheel { x, y, delta, vertical } => {
                    operations.push(Operation::MouseMove(MousePosition { x, y }));
                    operations.push(Operation::WheelRotations(WheelRotations {
                        is_vertical: vertical,
                        rotation_units: delta,
                    }));
                    RdpInputEvent::FastPath(keyboard.apply(operations))
                }
                Input::Copy { cut } => {
                    clipboard.arm_remote_copy();
                    let scan = if cut { 0x2du16 } else { 0x2eu16 };
                    RdpInputEvent::FastPath(keyboard.apply([
                        Operation::KeyPressed(0x1du16.into()), Operation::KeyPressed(scan.into()),
                        Operation::KeyReleased(scan.into()), Operation::KeyReleased(0x1du16.into()),
                    ]))
                }
                Input::Paste { value } => {
                    if value.encode_utf16().count() > 32_768 { continue; }
                    let Some(value) = clipboard.paste(value) else { continue; };
                    for character in value.chars().take(32_768) {
                        operations.push(Operation::UnicodeKeyPressed(character));
                        operations.push(Operation::UnicodeKeyReleased(character));
                        if operations.len() >= 64 {
                            let event = RdpInputEvent::FastPath(keyboard.apply(operations.drain(..)));
                            if !send(&sender, event) { return; }
                        }
                    }
                    RdpInputEvent::FastPath(keyboard.apply(operations))
                }
            };
            if !send(&sender, event) { return; }
        }
        sender.request_close();
    });

    let driver = client.run();
    tokio::pin!(driver);
    let mut driving = true;
    let mut frame = Vec::new();
    loop {
        let event = tokio::select! {
            biased;
            event = output.recv() => event,
            () = &mut driver, if driving => {
                driving = false;
                continue;
            },
        };
        let Some(event) = event else { break; };
        match event {
            RdpOutputEvent::Connected => report(2, "")?,
            RdpOutputEvent::LoginComplete => report(6, "")?,
            RdpOutputEvent::NetworkCharacteristics { average_rtt_ms, bandwidth_kbps, .. } => {
                let report_body = serde_json::json!({
                    "latencyMs": average_rtt_ms, "bandwidthKbps": bandwidth_kbps,
                });
                report(7, &report_body.to_string())?;
            }
            RdpOutputEvent::Image { buffer, width, height } => {
                frame.clear();
                frame.extend_from_slice(&width.get().to_le_bytes());
                frame.extend_from_slice(&height.get().to_le_bytes());
                frame.reserve(buffer.len() * 4);
                for color in buffer {
                    frame.extend_from_slice(&(color | 0xff00_0000).to_le_bytes());
                }
                write_packet(&mut io::stdout().lock(), 1, &frame)?;
            }
            RdpOutputEvent::ConnectionFailure(error) => {
                report(4, &error.to_string())?;
                break;
            }
            RdpOutputEvent::Terminated(result) => {
                match result {
                    Ok(reason) => report(3, &reason.to_string())?,
                    Err(error) => report(4, &error.to_string())?,
                }
                break;
            }
            _ => {}
        }
    }
    Ok(())
}
