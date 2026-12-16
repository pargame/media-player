// Word 편집기(docx-editor.dev)에 열린 문서를 AI 연동이 읽고 고치는 곳. 앱의 read_document·edit_document가 여기로 온다.
//
// 편집기가 내어 주는 자동화 창구(createBrowserAutomationHost)를 쓴다. 한 번의 execute에 담은 고치기는 모두 한 묶음으로
// 들어가서 실행 취소 한 번으로 되돌아가고, 하나라도 거절되면 아무것도 바뀌지 않는다.
//
// 문단을 가리키는 ref는 읽는 순서로 1부터 센 번호(p3)이고, 표 안의 문단도 같은 줄에서 함께 센다.
// 표 안 문단에는 어느 표의 몇 행 몇 열인지 적어 준다.
import { createBrowserAutomationHost } from '@docx-editor.dev/core/editor';

const DEFAULT_COUNT = 200;
const MAX_CHARS = 40000;
const MAX_FOUND = 200;
const REF = /^p(\d+)$/i;
const ALIGN = { left: 'Left', center: 'Centered', right: 'Right', justify: 'Justified' };

class EditError extends Error {}

export function createDocumentAccess(currentEditor) {
  let host = null;
  let hostEditor = null;
  // 문서가 바뀔 때까지 기억해 두는 문단 목록.
  let outline = null;

  function automation() {
    const editor = currentEditor();
    if (!editor) throw new Error('Word 편집기가 아직 준비되지 않았어요');
    if (editor !== hostEditor) {
      host?.dispose();
      host = createBrowserAutomationHost(editor);
      hostEditor = editor;
      outline = null;
    }
    return host;
  }

  // 읽는 일 여러 개를 한 번에 물어 값만 돌려받는다.
  function ask(operations) {
    if (operations.length === 0) return [];
    const response = automation().execute({ operations });
    return response.results.map((result, i) => {
      if (result.status !== 'ok') throw new Error(result.error?.message ?? `편집기가 ${operations[i].op}에 답하지 않았어요`);
      return result.value;
    });
  }

  function paragraphs() {
    const revision = automation().revision();
    if (outline?.revision === revision) return outline;
    const [document] = ask([{ op: 'getDocument' }]);
    const [body] = ask([{ op: 'getBody', document: document.handle }]);
    // 본문의 문단 목록에는 표 안 문단도 읽는 순서대로 들어 있다. 표를 따라 내려가며 어느 칸의 문단인지만 적어 둔다.
    const [all] = ask([{ op: 'getParagraphs', body: body.handle }]);
    const list = all.handles.map((handle) => ({ handle, note: '' }));
    const at = new Map(list.map((entry, i) => [entry.handle.ref, i]));
    label([{ body: body.handle, place: '' }], list, at);
    outline = { revision, body: body.handle, list };
    return outline;
  }

  // 여러 본문(문서 본문이나 표의 칸)에 든 표를 한꺼번에 훑고, 칸 안에 또 표가 있으면 한 겹씩 더 내려간다.
  function label(bodies, list, at) {
    while (bodies.length > 0) {
      const tables = ask(bodies.map(({ body }) => ({ op: 'getTables', scope: { body } })));
      const found = tables.flatMap((value, i) => value.handles.map((table, number) => ({ table, name: `${bodies[i].place ? `${bodies[i].place} 안 ` : ''}표${number + 1}` })));
      const rows = ask(found.map(({ table }) => ({ op: 'getTableRows', table })));
      const rowList = rows.flatMap((value, i) => value.handles.map((row, r) => ({ row, name: `${found[i].name} ${r + 1}행` })));
      const cells = ask(rowList.map(({ row }) => ({ op: 'getTableCells', row })));
      const cellList = cells.flatMap((value, i) => value.handles.map((cell, c) => ({ cell, place: `${rowList[i].name} ${c + 1}열` })));
      const inner = ask(cellList.map(({ cell }) => ({ op: 'getTableCellBody', cell })));
      const inside = ask(inner.map((value) => ({ op: 'getParagraphs', body: value.handle })));
      inside.forEach((value, i) => {
        for (const handle of value.handles) {
          const index = at.get(handle.ref);
          if (index !== undefined) list[index].note = cellList[i].place;
        }
      });
      // 문단이 여럿 든 칸만 그 안에 표가 있을 수 있다.
      bodies = cellList.map(({ place }, i) => ({ body: inner[i].handle, place })).filter((_, i) => inside[i].handles.length > 1);
    }
  }

  // 편집기는 문단 안 줄 바꿈을 세로 탭 글자로 적는다. 밖에서는 \n으로 보이게 한다(글자 수는 같다).
  const outward = (text) => text.replaceAll('\u000b', '\n');
  const inward = (text) => text.replace(/\r\n?/g, '\n').replaceAll('\n', '\u000b');

  function texts(entries) {
    return ask(entries.map(({ handle }) => ({ op: 'getText', target: handle, projection: 'model' }))).map((value) => outward(value.text));
  }

  function read(params = {}) {
    const { list } = paragraphs();
    const find = typeof params.find === 'string' && params.find.length > 0 ? params.find : null;
    const from = Math.max(1, Number(params.from) || 1);
    const count = Math.max(1, Number(params.count) || DEFAULT_COUNT);
    const items = [];
    let chars = 0;
    let to = from - 1;
    let next = null;
    // 글은 묶어서 물어본다.
    const step = 100;
    for (let at = from - 1; at < list.length && next === null; at += step) {
      const slice = list.slice(at, Math.min(at + step, list.length));
      const read = texts(slice);
      for (let i = 0; i < slice.length; i++) {
        const number = at + i + 1;
        if ((find ? items.length >= MAX_FOUND : number - from >= count) || chars > MAX_CHARS) {
          next = number;
          break;
        }
        to = number;
        if (find && !read[i].includes(find)) continue;
        const item = { ref: `p${number}`, text: read[i] };
        if (slice[i].note) item.note = slice[i].note;
        items.push(item);
        chars += item.text.length + 8;
      }
    }
    return { kind: 'docx', total: list.length, from, to, next, items };
  }

  function occurrences(text, find) {
    const found = [];
    for (let at = text.indexOf(find); at >= 0; at = text.indexOf(find, at + find.length)) found.push(at);
    return found;
  }

  function fontOf(edit, where) {
    const font = {};
    if (typeof edit.bold === 'boolean') font.bold = edit.bold;
    if (typeof edit.italic === 'boolean') font.italic = edit.italic;
    if (typeof edit.underline === 'boolean') font.underline = edit.underline ? 'Single' : 'None';
    if (typeof edit.strike === 'boolean') font.strikeThrough = edit.strike;
    if (edit.size !== undefined) {
      const size = Number(edit.size);
      if (!(size >= 1 && size <= 400)) throw new EditError(`${where}: size는 1~400(pt)이어야 해요`);
      font.size = size;
    }
    if (edit.color !== undefined) {
      if (!/^#[0-9a-f]{6}$/i.test(String(edit.color))) throw new EditError(`${where}: color는 #RRGGBB로 적어 주세요`);
      font.color = String(edit.color).toUpperCase();
    }
    if (edit.font !== undefined) font.name = String(edit.font);
    return font;
  }

  function edit(edits) {
    if (!Array.isArray(edits) || edits.length === 0) throw new EditError('edits에 고칠 것을 하나 이상 적어 주세요');
    const { list, body } = paragraphs();
    const cache = new Map();
    const textOf = (number) => {
      if (!cache.has(number)) cache.set(number, texts([list[number - 1]])[0]);
      return cache.get(number);
    };
    const resolve = (ref, where) => {
      const match = REF.exec(String(ref ?? '').trim());
      if (!match) throw new EditError(`${where}: "${ref}" ref를 읽지 못했어요. read_document가 준 ref(p3 등)를 그대로 적어 주세요`);
      const number = Number(match[1]);
      if (number < 1 || number > list.length) throw new EditError(`${where}: p${number} 문단이 없어요(p1~p${list.length})`);
      return number;
    };
    // 문단마다 글자를 바꾸는 자리(고치기 전 글 기준)를 모아 겹치는지 본다.
    const changes = new Map();
    const change = (number, start, length, text) => {
      if (!changes.has(number)) changes.set(number, []);
      changes.get(number).push({ start, length, text });
    };
    const formats = [];
    const inserts = [];
    const removes = new Set();
    const notes = [];
    let restructured = false;

    edits.forEach((item, index) => {
      const op = String(item?.op ?? '');
      const where = `${index + 1}번째 고치기(${op})`;
      const target = item.ref !== undefined && item.ref !== null ? resolve(item.ref, where) : null;
      const need = (name) => {
        if (typeof item[name] !== 'string') throw new EditError(`${where}: ${name} 값이 필요해요`);
        return name === 'find' ? item[name] : inward(item[name]);
      };
      switch (op) {
        case 'replace': {
          const find = need('find');
          const replacement = need('with');
          if (find.length === 0) throw new EditError(`${where}: find가 비어 있어요`);
          let hits;
          if (target !== null) hits = [[target, occurrences(textOf(target), find)]];
          else {
            const all = texts(list);
            all.forEach((text, i) => cache.set(i + 1, text));
            hits = all.map((text, i) => [i + 1, text.includes(find) ? occurrences(text, find) : []]);
          }
          hits = hits.filter(([, found]) => found.length > 0);
          const total = hits.reduce((sum, [, found]) => sum + found.length, 0);
          if (total === 0) throw new EditError(`${where}: "${find}" 글을 찾지 못했어요`);
          if (total > 1 && item.all !== true) {
            throw new EditError(`${where}: "${find}" 글이 ${total}군데 있어요(${hits.slice(0, 5).map(([number]) => `p${number}`).join(', ')} 등). 모두 바꾸려면 all을 true로, 하나만 바꾸려면 ref로 문단을 정하거나 find를 더 길게 적어 주세요`);
          }
          for (const [number, found] of hits) for (const start of found) change(number, start, find.length, replacement);
          notes.push(`"${find}" 글 ${total}군데를 바꿨어요`);
          break;
        }
        case 'set_text': {
          if (target === null) throw new EditError(`${where}: ref 값이 필요해요`);
          change(target, 0, textOf(target).length, need('text'));
          notes.push(`p${target} 문단의 글을 바꿨어요`);
          break;
        }
        case 'insert': {
          const text = need('text');
          const before = item.where === 'before';
          inserts.push({ target, where: before ? 'before' : 'after', text });
          notes.push(target !== null ? `p${target} ${before ? '앞' : '뒤'}에 문단을 넣었어요` : `문서 맨 ${before ? '앞' : '끝'}에 문단을 넣었어요`);
          restructured = true;
          break;
        }
        case 'delete': {
          if (target === null) throw new EditError(`${where}: ref 값이 필요해요`);
          removes.add(target);
          notes.push(`p${target} 문단을 지웠어요`);
          restructured = true;
          break;
        }
        case 'format': {
          if (target === null) throw new EditError(`${where}: ref 값이 필요해요`);
          const font = fontOf(item, where);
          if (item.align !== undefined && !ALIGN[item.align]) throw new EditError(`${where}: align은 left, center, right, justify 가운데 하나예요`);
          if (Object.keys(font).length === 0 && item.align === undefined) {
            throw new EditError(`${where}: 바꿀 서식(bold, italic, underline, strike, size, color, font, align)을 하나 이상 적어 주세요`);
          }
          if (item.align !== undefined) formats.push({ target, align: ALIGN[item.align] });
          if (Object.keys(font).length > 0) {
            if (typeof item.find === 'string' && item.find.length > 0) {
              const found = occurrences(textOf(target), item.find);
              if (found.length === 0) throw new EditError(`${where}: p${target}에서 "${item.find}" 글을 찾지 못했어요`);
              for (const start of found) formats.push({ target, start, length: item.find.length, font });
            } else formats.push({ target, start: 0, length: null, font });
          }
          notes.push(`p${target} 문단의 서식을 바꿨어요`);
          break;
        }
        default:
          throw new EditError(`${where}: Word 문서에서 쓸 수 있는 op는 replace, set_text, insert, delete, format이에요`);
      }
    });

    for (const [number, found] of changes) {
      found.sort((x, y) => x.start - y.start);
      for (let i = 1; i < found.length; i++) {
        if (found[i - 1].start + found[i - 1].length > found[i].start) throw new EditError(`p${number}에서 고치기끼리 같은 글자를 건드려요. 나눠서 보내 주세요`);
      }
    }
    for (const number of removes) {
      if (changes.has(number) || formats.some((f) => f.target === number) || inserts.some((i) => i.target === number)) {
        throw new EditError(`p${number} 문단은 지우면서 함께 고칠 수 없어요`);
      }
    }

    // 편집기는 한 묶음(execute)에서 같은 문단을 한 가지 방법으로만 고치게 한다. 그래서 일을 종류별 묶음으로 나눠 차례로 넣는다.
    // 문단을 가리키는 값은 문서가 바뀌어도 그대로이고, 글자 자리는 서식 → 글 순서로 넣으면 고치기 전 기준이 그대로 맞는다.
    // 거절되기 쉬운 지우기를 맨 먼저 넣어서, 거절되면 아무것도 바뀌지 않은 채로 끝나게 한다.
    const handleOf = (number) => list[number - 1].handle;
    const spanOf = (number, start, length) => ({ start: { paragraph: handleOf(number), offset: start }, end: { paragraph: handleOf(number), offset: start + length } });
    const batches = [];
    if (removes.size > 0) batches.push([...removes].map((number) => ({ op: 'deleteParagraph', paragraph: handleOf(number) })));
    // 같은 열쇠(문단)를 가진 일이 한 묶음에 둘 들어가지 않게 뒤 묶음으로 미룬다.
    const spread = (items) => {
      const rounds = [];
      const used = new Map();
      for (const { key, operation } of items) {
        const round = (used.get(key) ?? -1) + 1;
        used.set(key, round);
        (rounds[round] ??= []).push(operation);
      }
      batches.push(...rounds);
    };
    spread(formats.map((format) => (format.align
      ? { key: `align:${format.target}`, operation: { op: 'setParagraphFormat', paragraph: { paragraph: handleOf(format.target) }, format: { alignment: format.align } } }
      : { key: `font:${format.target}`, operation: { op: 'setFont', span: format.length === null ? { paragraph: handleOf(format.target) } : spanOf(format.target, format.start, format.length), font: format.font } })));
    const writes = [...changes].flatMap(([number, found]) => found.map(({ start, length, text }) => ({ op: 'replaceSpan', span: spanOf(number, start, length), text })));
    if (writes.length > 0) batches.push(writes);
    // 한 자리에 여러 문단을 넣으면 적힌 순서대로 놓이게 한다. 뒤에 넣는 것은 나중 것부터 넣어야 순서가 맞는다.
    const pick = (where, onBody, backwards) => {
      const picked = inserts.filter((insert) => insert.where === where && (insert.target === null) === onBody);
      return backwards ? picked.reverse() : picked;
    };
    const insertOf = (insert) => ({
      key: insert.target !== null ? `p:${insert.target}` : 'body',
      operation: { op: 'insertParagraph', anchor: insert.target !== null ? { paragraph: handleOf(insert.target) } : { body, at: insert.where === 'before' ? 'first' : 'last' }, where: insert.where, text: insert.text },
    });
    spread([...pick('before', false, false), ...pick('after', false, true)].map(insertOf));
    // 문서 맨 앞·맨 끝에 넣는 것은 넣을 때마다 맨 앞·맨 끝이 바뀌므로 순서가 반대다.
    spread([...pick('before', true, true), ...pick('after', true, false)].map(insertOf));

    const editor = currentEditor();
    const group = editor.beginHistoryGroup?.();
    // 여러 묶음을 실행 취소 한 번으로 되돌아가게 잇는다.
    const run = group ? automation().beginHistoryGroupRun?.(group) : null;
    let written = 0;
    let failure = null;
    try {
      for (const operations of batches) {
        const response = run ? run.execute({ operations }) : automation().execute({ operations });
        const failed = response ? response.results.findIndex((result) => result.status === 'error') : -1;
        if (!response || failed >= 0) {
          const error = response?.results[failed].error;
          if (!error) failure = '편집기가 고치기를 받지 않았어요';
          else if (error.detail === 'block-required') failure = '본문이나 표의 칸에 하나뿐인 문단은 지울 수 없어요. 글을 비우려면 set_text로 빈 글을 넣어 주세요';
          else failure = `${error.message}${error.detail ? ` (${error.detail})` : ''}`;
          break;
        }
        if (response.changed) written++;
      }
    } finally {
      run?.finish();
      group?.end();
    }
    if (failure !== null) {
      // 앞 묶음이 이미 들어갔으면 되돌려서, 하나라도 거절되면 아무것도 바뀌지 않게 한다.
      for (let i = 0; i < (run ? Math.min(written, 1) : written); i++) editor.exec({ type: 'undo' });
      throw new EditError(`고치지 못해서 아무것도 바꾸지 않았어요: ${failure}`);
    }
    outline = null;
    return { notes, restructured };
  }

  return { read, edit };
}
