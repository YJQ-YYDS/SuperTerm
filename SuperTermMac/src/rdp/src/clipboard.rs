use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Duration, Instant};

use ironrdp::client::rdp::{RdpInputEvent, RdpInputSender};
use ironrdp::cliprdr::backend::{ClipboardMessage, CliprdrBackend, CliprdrBackendFactory};
use ironrdp::cliprdr::pdu::{
    ClipboardFormat, ClipboardFormatId, ClipboardGeneralCapabilityFlags, FileContentsRequest,
    FileContentsResponse, FormatDataRequest, FormatDataResponse, LockDataId,
};
use ironrdp::core::IntoOwned;
use ironrdp::input::{Database, Operation};

use crate::report;

const TEXT: ClipboardFormatId = ClipboardFormatId::CF_UNICODETEXT;

#[derive(Default)]
struct ClipboardState {
    ready: bool,
    waiting_for_offer_ack: bool,
    local_text: Option<String>,
    copy_until: Option<Instant>,
    waiting_for_remote_text: bool,
}

#[derive(Clone, Default)]
pub struct TextClipboard {
    state: Arc<Mutex<ClipboardState>>,
    sender: Arc<OnceLock<RdpInputSender>>,
}

// Clipboard contents must not appear in diagnostic output.
impl std::fmt::Debug for TextClipboard {
    fn fmt(&self, formatter: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        formatter.write_str("TextClipboard")
    }
}

impl TextClipboard {
    pub fn attach(&self, sender: RdpInputSender) {
        let _ = self.sender.set(sender);
    }

    pub fn arm_remote_copy(&self) {
        self.state.lock().unwrap().copy_until = Some(Instant::now() + Duration::from_secs(3));
    }

    pub fn paste(&self, value: String) -> Option<String> {
        let mut state = self.state.lock().unwrap();
        if !state.ready {
            return Some(value);
        }
        if state.waiting_for_offer_ack {
            let _ = report(9, "正在等待远端接收剪贴板，请稍后再粘贴。");
            return None;
        }
        state.copy_until = None;
        state.local_text = Some(value.replace("\r\n", "\n").replace('\n', "\r\n"));
        state.waiting_for_offer_ack = true;
        self.post(ClipboardMessage::SendInitiateCopy(vec![ClipboardFormat::new(TEXT)]));
        None
    }

    fn post(&self, message: ClipboardMessage) {
        if let Some(sender) = self.sender.get() {
            let _ = sender.send_clipboard(message);
        }
    }
}

ironrdp::core::impl_as_any!(TextClipboard);

impl CliprdrBackendFactory for TextClipboard {
    fn build_cliprdr_backend(&self) -> Box<dyn CliprdrBackend> {
        *self.state.lock().unwrap() = ClipboardState::default();
        Box::new(self.clone())
    }
}

impl CliprdrBackend for TextClipboard {
    fn temporary_directory(&self) -> &str { "" }
    fn client_capabilities(&self) -> ClipboardGeneralCapabilityFlags {
        ClipboardGeneralCapabilityFlags::empty()
    }
    fn on_ready(&mut self) {
        self.state.lock().unwrap().ready = true;
    }
    fn on_request_format_list(&mut self) {
        self.post(ClipboardMessage::SendInitiateCopy(Vec::new()));
    }
    fn on_process_negotiated_capabilities(&mut self, _: ClipboardGeneralCapabilityFlags) {}
    fn on_file_contents_request(&mut self, _: FileContentsRequest) {}
    fn on_file_contents_response(&mut self, _: FileContentsResponse<'_>) {}
    fn on_lock(&mut self, _: LockDataId) {}
    fn on_unlock(&mut self, _: LockDataId) {}

    fn on_format_list_response(&mut self, ok: bool) {
        let mut state = self.state.lock().unwrap();
        if !std::mem::take(&mut state.waiting_for_offer_ack) {
            return;
        }
        if !ok || state.local_text.is_none() {
            state.local_text = None;
            let _ = report(9, "远端未接受剪贴板文本，请重新粘贴。");
            return;
        }
        drop(state);
        let mut keyboard = Database::new();
        let keys = keyboard.apply([
            Operation::KeyPressed(0x1du16.into()), Operation::KeyPressed(0x2fu16.into()),
            Operation::KeyReleased(0x2fu16.into()), Operation::KeyReleased(0x1du16.into()),
        ]);
        if let Some(sender) = self.sender.get() {
            // This runs on the protocol driver. It cannot wait for its own input queue.
            if sender.try_send(RdpInputEvent::FastPath(keys)).is_err() {
                let _ = report(9, "远端输入繁忙，请重新粘贴。");
            }
        }
    }

    fn on_remote_copy(&mut self, formats: &[ClipboardFormat]) {
        let mut state = self.state.lock().unwrap();
        state.local_text = None;
        if state.waiting_for_remote_text ||
            !state.copy_until.is_some_and(|deadline| Instant::now() <= deadline) {
            return;
        }
        if formats.iter().any(|format| format.id() == TEXT) {
            state.copy_until = None;
            state.waiting_for_remote_text = true;
            self.post(ClipboardMessage::SendInitiatePaste(TEXT));
        }
    }

    fn on_format_data_request(&mut self, request: FormatDataRequest) {
        let state = self.state.lock().unwrap();
        let response = match &state.local_text {
            Some(text) if request.format == TEXT => FormatDataResponse::new_unicode_string(text),
            _ => FormatDataResponse::new_error(),
        };
        self.post(ClipboardMessage::SendFormatData(response.into_owned()));
    }

    fn on_format_data_response(&mut self, response: FormatDataResponse<'_>) {
        if !std::mem::take(&mut self.state.lock().unwrap().waiting_for_remote_text) {
            return;
        }
        if response.data().len() <= 65_538 && !response.is_error() {
            if let Ok(text) = response.to_unicode_string() {
                let _ = report(8, &text.replace("\r\n", "\n"));
            }
        }
    }
}
