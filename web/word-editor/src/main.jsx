// 앱(WebEditorView)과 docx-editor.dev 사이를 잇는 페이지. 앱이 보낸 요청({ id, method, params })을 편집기로 옮기고
// 결과를 { kind: 'reply', id, ok, result | error }로 돌려준다. 그 밖에 알리는 것: ready, failed, dirty, key.
// 요청: load, export, saved, 그리고 AI 연동이 쓰는 read, edit(document.js).
import { useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { DocxEditor, useFonts } from '@docx-editor.dev/react';
import { packagedFonts } from '@docx-editor.dev/fonts';
import '@docx-editor.dev/core/styles/editor.css';
import './chrome.css';
import { fitChromePill } from './chrome.js';
import { createDocumentAccess } from './document.js';

const host = window.chrome.webview;
const send = (message) => host.postMessage(message);

// 앱이 맡는 단축키. 편집기 안에 포커스가 있으면 앱 창이 키를 받지 못하므로 여기서 가로채 넘긴다.
// e.code로 견주어 한글 입력 상태(예: Ctrl+ㄴ)에서도 같은 키로 본다.
const appKeys = new Set(['KeyS', 'KeyO', 'KeyP', 'KeyW', 'KeyT', 'KeyN', 'Tab', 'F4']);
window.addEventListener('keydown', (e) => {
  const control = e.ctrlKey || e.metaKey;
  const take = (control && appKeys.has(e.code)) || e.code === 'F11';
  // Esc는 편집기 대화상자도 닫아야 하므로 막지 않고 알리기만 한다(앱은 전체 화면일 때만 쓴다).
  if (!take && e.code !== 'Escape') return;
  if (take) {
    e.preventDefault();
    e.stopImmediatePropagation();
  }
  send({ kind: 'key', code: e.code, ctrl: control, shift: e.shiftKey, alt: e.altKey });
}, true);

// Ctrl+휠로 확대·축소한다. 편집기는 Ctrl+= / Ctrl+- / Ctrl+0만 받으므로 휠은 여기서 배율로 바꾼다. 한 칸에 약 1.16배.
window.addEventListener('wheel', (e) => {
  const editor = (e.ctrlKey || e.metaKey) && bridge.editor?.current?.getEditor();
  if (!editor) return;
  e.preventDefault();
  e.stopImmediatePropagation();
  const zoom = Math.min(5, Math.max(0.25, editor.getZoom() * Math.exp(-e.deltaY * 0.0015)));
  editor.setZoom(Math.round(zoom * 100) / 100);
}, { capture: true, passive: false });

const saveKey = () => send({ kind: 'key', code: 'KeyS', ctrl: true, shift: false, alt: false });

function toBase64(bytes) {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  return btoa(text);
}
const fromBase64 = (text) => Uint8Array.from(atob(text), (c) => c.charCodeAt(0));

// 앱의 요청을 React 화면 밖에서 받아 화면에 넘기는 자리.
const bridge = { open: null, editor: null, dirty: false, pendingLoad: null };
const setDirty = (value) => {
  if (bridge.dirty === value) return;
  bridge.dirty = value;
  send({ kind: 'dirty', dirty: value });
};
// AI 연동이 문서를 읽고 고치는 길.
const documents = createDocumentAccess(() => bridge.editor?.current?.getEditor() ?? null);

function App() {
  const ref = useRef(null);
  const [doc, setDoc] = useState(null);
  // Calibri·Cambria 같은 글꼴은 같은 너비의 공개 글꼴로 그리고, 맑은 고딕처럼 그 밖의 글꼴은 이 PC에 깔린 글꼴을 읽어 쓴다.
  const fonts = useFonts(packagedFonts());

  useEffect(() => {
    bridge.open = (next) => setDoc(next);
    bridge.editor = ref;
    send({ kind: 'ready' });
  }, []);

  if (!doc) return null;
  return (
    <DocxEditor
      key={doc.key}
      ref={ref}
      document={doc.bytes}
      title={doc.name}
      fonts={fonts}
      localFonts="read"
      mode="edit"
      colorMode="system"
      onSave={saveKey}
      onReady={() => {
        bridge.pendingLoad?.resolve({ pageCount: 0 });
        bridge.pendingLoad = null;
      }}
      onChange={(change) => {
        if (!change.source) setDirty(true);
      }}
    />
  );
}

const methods = {
  load({ name, data }) {
    bridge.dirty = false;
    return new Promise((resolve, reject) => {
      bridge.pendingLoad = { resolve, reject };
      bridge.open({ key: Date.now(), name, bytes: fromBase64(data) });
    });
  },
  async export() {
    const buffer = await bridge.editor.current?.save();
    if (!buffer) throw new Error('문서를 꺼내지 못했어요');
    return toBase64(new Uint8Array(buffer));
  },
  async saved() {
    setDirty(false);
    return true;
  },
  read: (params) => documents.read(params),
  edit(edits) {
    const result = documents.edit(edits);
    setDirty(true);
    return result;
  },
};

host.addEventListener('message', async (event) => {
  const { id, method, params } = event.data ?? {};
  if (!methods[method]) return;
  try {
    send({ kind: 'reply', id, ok: true, result: await methods[method](params ?? {}) });
  } catch (error) {
    send({ kind: 'reply', id, ok: false, error: String(error?.message ?? error) });
  }
});

window.addEventListener('error', (e) => send({ kind: 'failed', message: String(e.message) }));
createRoot(document.getElementById('root')).render(<App />);
fitChromePill();
