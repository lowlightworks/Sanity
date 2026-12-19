// Sanity's anonymous stats endpoint: a Google Apps Script web app attached to a Google Sheet.
// The mod sends one small JSON packet per player per in-game day (while sharing is on). This script checks that
// it looks like a Sanity packet and appends it as one row in a tab named after the mod version (e.g. "0.0.3",
// "0.1.0"). It does nothing else: it reads no other data and keeps nothing about the sender (Apps Script doesn't
// pass on who sent a request). Setup steps are in tools/README.md.

const FALLBACK_SHEET = 'other';
const MAX_CHARS = 64 * 1024;   // single packet (~2-4 KB) or a small batch
const TAB_ROW_LIMIT = 45000;
const HEADER_ROW = ['received', 'schema', 'mod', 'session', 'day', 'moon', 'players', 'json'];

function doPost(e) {
  try {
    const body = e && e.postData ? String(e.postData.contents || '') : '';
    if (body.length === 0 || body.length > MAX_CHARS) {
      return reply('rejected');
    }
    const parsed = JSON.parse(body);
    const isBatch = Array.isArray(parsed);
    const candidates = isBatch ? parsed : [parsed];
    if (!isBatch && !looksLikeAPacket(parsed)) {
      return reply('rejected');
    }

    const now = new Date();
    const groups = {};
    let validCount = 0;
    for (let i = 0; i < candidates.length; i++) {
      const packet = candidates[i];
      if (!looksLikeAPacket(packet)) {
        continue;
      }
      const tabName = sheetNameFor(packet.mod);
      if (!groups[tabName]) {
        groups[tabName] = [];
      }
      groups[tabName].push([
        now,
        packet.schema,
        String(packet.mod).slice(0, 40),
        String(packet.session).slice(0, 16),
        Number(packet.day) || 0,
        packet.moon && typeof packet.moon.name === 'string' ? packet.moon.name.slice(0, 48) : '',
        Number(packet.players) || 0,
        isBatch ? JSON.stringify(packet) : body,
      ]);
      validCount++;
    }
    if (validCount === 0) {
      return reply('rejected');
    }

    const lock = LockService.getScriptLock();
    lock.waitLock(15000);
    try {
      const book = SpreadsheetApp.getActiveSpreadsheet();
      const tabNames = Object.keys(groups);
      for (let i = 0; i < tabNames.length; i++) {
        const baseName = tabNames[i];
        const rows = groups[baseName];
        const target = sheetForAppend(book, baseName);
        const lastRow = target.getLastRow();
        target.getRange(lastRow + 1, 1, rows.length, 8).setValues(rows);
      }
    } finally {
      lock.releaseLock();
    }
    return reply('ok');
  } catch (err) {
    return reply('error');
  }
}

// Route "0.1.0+a1b2c3d" -> "0.1.0". Unexpected or custom version strings go to FALLBACK_SHEET.
function sheetNameFor(mod) {
  const version = String(mod || '').split('+')[0].trim();
  return /^\d+\.\d+\.\d+$/.test(version) ? version : FALLBACK_SHEET;
}

// Only the shape is checked: a schema number, a mod version, a session code and a day number.
function looksLikeAPacket(p) {
  return p !== null && typeof p === 'object' && !Array.isArray(p)
    && typeof p.schema === 'number'
    && typeof p.mod === 'string'
    && typeof p.session === 'string' && /^[0-9a-f]{1,16}$/.test(p.session)
    && typeof p.day === 'number';
}

function sheetForAppend(book, baseName) {
  let part = 1;
  while (true) {
    const name = part === 1 ? baseName : baseName + '-p' + part;
    let target = book.getSheetByName(name);
    if (!target) {
      target = book.insertSheet(name);
      target.appendRow(HEADER_ROW);
      return target;
    }
    if (target.getLastRow() < TAB_ROW_LIMIT) {
      return target;
    }
    part++;
  }
}

function reply(text) {
  return ContentService.createTextOutput(text);
}
