'use strict';

const fs = require('node:fs');
const path = require('node:path');

/**
 * 极简 JSON 状态存储：原子写入 + 合并节流，避免每笔行情都刷盘。
 */
class JsonStore {
  constructor(filePath, { logger = console } = {}) {
    this.file = path.resolve(filePath);
    this.logger = logger;
    this._timer = null;
    this._pending = null;
    this._lastWriteAt = 0;
    this.lastLoadError = null;
  }

  load() {
    try {
      const raw = fs.readFileSync(this.file, 'utf8');
      const parsed = JSON.parse(raw);
      this.lastLoadError = null;
      return parsed && typeof parsed === 'object' ? parsed : null;
    } catch (err) {
      if (err && err.code === 'ENOENT') return null;
      this.lastLoadError = err;
      // 文件损坏时备份一份，避免新状态直接覆盖后难以排查。
      try {
        if (err instanceof SyntaxError) {
          const backup = `${this.file}.corrupt-${Date.now()}`;
          fs.copyFileSync(this.file, backup);
          this.logger.warn?.(`[store] 状态文件损坏，已备份到 ${backup}`);
        }
      } catch {
        /* 忽略备份失败 */
      }
      return null;
    }
  }

  save(state) {
    fs.mkdirSync(path.dirname(this.file), { recursive: true });
    const payload = JSON.stringify(state);
    const tmp = `${this.file}.tmp-${process.pid}`;
    fs.writeFileSync(tmp, payload, 'utf8');
    try {
      fs.renameSync(tmp, this.file);
    } catch (err) {
      // Windows 上极少数情况下 rename 会因文件被占用而失败，退回直接写目标文件。
      try {
        fs.writeFileSync(this.file, payload, 'utf8');
      } finally {
        try {
          fs.unlinkSync(tmp);
        } catch {
          /* ignore */
        }
      }
      if (err && !fs.existsSync(this.file)) throw err;
    }
    this._lastWriteAt = Date.now();
  }

  /** 延迟合并写入；状态对象按引用保存，写入时取最新内容。 */
  scheduleSave(state, delayMs = 250) {
    this._pending = state;
    if (this._timer) return;
    this._timer = setTimeout(() => {
      this._timer = null;
      const pending = this._pending;
      this._pending = null;
      if (!pending) return;
      try {
        this.save(pending);
      } catch (err) {
        this.logger.error?.('[store] 保存状态失败:', err.message);
      }
    }, delayMs);
    if (typeof this._timer.unref === 'function') this._timer.unref();
  }

  flush() {
    if (this._timer) {
      clearTimeout(this._timer);
      this._timer = null;
    }
    const pending = this._pending || null;
    this._pending = null;
    if (!pending) return false;
    this.save(pending);
    return true;
  }

  close() {
    try {
      this.flush();
    } catch (err) {
      this.logger.error?.('[store] 关闭时保存失败:', err.message);
    }
  }
}

module.exports = { JsonStore };
