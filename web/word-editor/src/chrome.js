// 위쪽 둥근 막대의 바탕을 보이는 마지막 단추까지만 그리고, 남는 자리의 반만큼 옮겨 가운데에 둔다(chrome.css의 --pill-width, --pill-shift).
// 창 너비가 바뀌거나 도구 모음이 단추를 접고 펼 때마다 다시 잰다.
const END_PADDING = 8;

function visible(element) {
  const style = getComputedStyle(element);
  return element.offsetWidth > 0 && style.visibility !== 'hidden' && style.position !== 'absolute' && style.position !== 'fixed';
}

function fit(header) {
  const toolbar = header.querySelector('.docx-toolbar');
  const style = getComputedStyle(header);
  const room = header.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
  const start = header.firstElementChild.getBoundingClientRect().left;
  const items = toolbar ? [...toolbar.children].filter(visible) : [];
  const last = items.at(-1) ?? header.firstElementChild;
  if (!last) return;
  const width = Math.min(room, Math.ceil(last.getBoundingClientRect().right - start + END_PADDING));
  header.style.setProperty('--pill-width', `${width}px`);
  header.style.setProperty('--pill-shift', `${Math.floor((room - width) / 2)}px`);
}

export function fitChromePill() {
  let header = null;
  let frame = 0;
  const schedule = () => {
    cancelAnimationFrame(frame);
    frame = requestAnimationFrame(() => header && fit(header));
  };
  const resize = new ResizeObserver(schedule);
  const changes = new MutationObserver(schedule);
  // 편집기는 문서를 열 때마다 새로 그려지므로, 제목 줄이 바뀌면 다시 붙는다.
  const attach = () => {
    const next = document.querySelector('.docx-editor > div:first-child');
    if (next === header) return;
    resize.disconnect();
    changes.disconnect();
    header = next;
    if (!header) return;
    resize.observe(header);
    changes.observe(header.lastElementChild, { childList: true, subtree: true, attributes: true, attributeFilter: ['style', 'hidden', 'class'] });
    schedule();
  };
  new MutationObserver(attach).observe(document.getElementById('root'), { childList: true, subtree: true });
  attach();
}
