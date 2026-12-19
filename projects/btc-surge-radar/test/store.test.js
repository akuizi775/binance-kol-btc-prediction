'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JsonStore } = require('../src/store');

const DATA_DIR = path.join(__dirname, '..', 'data');

function tmpFile(name) {
  fs.mkdirSync(DATA_DIR, { recursive: true });
  return path.join(DATA_DIR, `test-${name}-${process.pid}-${Date.now()}.json`);
}

function cleanup(file) {
  for (const suffix of ['', '.corrupt-']) {
    try {
      for (const name of fs.readdirSync(path.dirname(file))) {
        if (suffix && name.startsWith(path.basename(file) + suffix)) {
          fs.unlinkSync(path.join(path.dirname(file), name));
        }
      }
      if (!suffix && fs.existsSync(file)) fs.unlinkSync(file);
    } catch {
      /* ignore */
    }
  }
}

test('JsonStore 读写往返、原子写入与节流刷新', async () => {
  const file = tmpFile('roundtrip');
  try {
    const store = new JsonStore(file, { logger: { warn() {}, error() {} } });
    assert.equal(store.load(), null);
    const state = { version: 1, account: { balance: 10000 }, settings: { autoTrade: true } };
    store.save(state);
    const loaded = store.load();
    assert.deepEqual(loaded, state);

    // scheduleSave 合并为一次写入，flush 立即落盘
    store.scheduleSave({ version: 1, account: { balance: 12000 } }, 5000);
    store.scheduleSave({ version: 1, account: { balance: 13000 } }, 5000);
    assert.equal(store.flush(), true);
    assert.equal(store.load().account.balance, 13000);
    assert.equal(store.flush(), false);

    // 写入后没有遗留临时文件
    const leftovers = fs.readdirSync(DATA_DIR).filter((name) => name.startsWith(path.basename(file) + '.tmp'));
    assert.deepEqual(leftovers, []);
  } finally {
    cleanup(file);
  }
});

test('损坏的 JSON 状态文件返回 null 并备份原文件', () => {
  const file = tmpFile('corrupt');
  try {
    fs.writeFileSync(file, '{not-valid-json', 'utf8');
    const warnings = [];
    const store = new JsonStore(file, { logger: { warn: (m) => warnings.push(m), error() {} } });
    assert.equal(store.load(), null);
    assert.ok(store.lastLoadError instanceof SyntaxError);
    assert.equal(warnings.length, 1);
    const backups = fs.readdirSync(DATA_DIR).filter((name) => name.startsWith(path.basename(file) + '.corrupt-'));
    assert.equal(backups.length, 1);
    assert.equal(fs.readFileSync(path.join(DATA_DIR, backups[0]), 'utf8'), '{not-valid-json');
  } finally {
    cleanup(file);
  }
});
