'use strict';

(() => {
  // ====================================================================== 基础工具

  const $ = (id) => document.getElementById(id);
  const pad2 = (n) => String(n).padStart(2, '0');
  const MONO_FONT = '"Cascadia Mono", "Consolas", "SFMono-Regular", monospace';

  const SETTING_KEYS = [
    'windowSec',
    'thresholdPct',
    'cooldownSec',
    'autoTrade',
    'marginPerTrade',
    'leverage',
    'tpPct',
    'slPct',
    'maxHoldSec',
    'feeRatePct',
    'slippageBps',
  ];

  const STATE_PILL_LABELS = {
    warmup: '等待行情',
    calm: '平稳',
    'watch-up': '关注 · 偏多',
    'watch-down': '关注 · 偏空',
    'alert-up': '急涨触发',
    'alert-down': '急跌触发',
  };

  const STRENGTH_LABELS = {
    normal: '明显异动',
    strong: '强信号',
    extreme: '极强信号',
  };

  const REASON_LABELS = {
    TAKE_PROFIT: '止盈',
    STOP_LOSS: '止损',
    TIMEOUT: '超时平仓',
    REVERSE_SIGNAL: '新方向信号',
    MANUAL: '手动平仓',
    LIQUIDATION: '强制平仓',
  };

  const REASON_CLASSES = {
    TAKE_PROFIT: 'tp',
    STOP_LOSS: 'sl',
    REVERSE_SIGNAL: 'reverse',
    LIQUIDATION: 'liq',
  };

  const ERROR_TEXT = {
    POSITION_EXISTS: '当前已有持仓，请先平仓',
    INSUFFICIENT_BALANCE: '可用余额不足，当前设置下未开仓',
    NO_PRICE: '行情尚未就绪，请稍后再试',
    MIN_NOTIONAL: '保证金过小，低于最小下单数量要求',
    INVALID_SIDE: '无效的交易方向',
    INVALID_SETTINGS: '设置参数无效',
    INVALID_INITIAL_BALANCE: '初始资金需在 100–100,000,000 USDT 之间',
    NO_POSITION: '当前没有持仓',
    OPEN_FAILED: '开仓失败',
    PAYLOAD_TOO_LARGE: '请求内容过大',
    METHOD_NOT_ALLOWED: '请求方式不被允许',
  };

  function num(v) {
    return typeof v === 'number' && Number.isFinite(v) ? v : null;
  }

  function fmtNum(n, digits = 2) {
    const v = num(Number(n));
    if (v == null) return '--';
    return v.toLocaleString('en-US', { minimumFractionDigits: digits, maximumFractionDigits: digits });
  }

  function fmtPrice(n) {
    return fmtNum(n, 2);
  }

  function fmtChartPrice(n) {
    const v = num(Number(n));
    if (v == null) return '--';
    return v.toLocaleString('en-US', { minimumFractionDigits: 1, maximumFractionDigits: 1 });
  }

  function fmtQty(n) {
    return fmtNum(n, 3);
  }

  function fmtSigned(n, digits = 2) {
    const v = num(Number(n));
    if (v == null) return '--';
    const sign = v > 0 ? '+' : v < 0 ? '-' : '';
    return `${sign}${Math.abs(v).toLocaleString('en-US', { minimumFractionDigits: digits, maximumFractionDigits: digits })}`;
  }

  function fmtPct(n, digits = 2) {
    const v = num(Number(n));
    if (v == null) return '--';
    const sign = v > 0 ? '+' : '';
    return `${sign}${v.toFixed(digits)}%`;
  }

  function fmtCompact(n) {
    const v = num(Number(n));
    if (v == null) return '--';
    if (Math.abs(v) >= 1e8) return `${(v / 1e8).toFixed(1)}亿`;
    if (Math.abs(v) >= 1e4) return `${(v / 1e4).toFixed(1)}万`;
    return v.toFixed(0);
  }

  function fmtDuration(sec) {
    const s = Math.max(0, Math.floor(Number(sec) || 0));
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const r = s % 60;
    return h > 0 ? `${h}:${pad2(m)}:${pad2(r)}` : `${pad2(m)}:${pad2(r)}`;
  }

  function fmtHold(sec) {
    const s = Math.max(0, Number(sec) || 0);
    if (s >= 60) {
      const m = Math.floor(s / 60);
      const r = Math.round(s % 60);
      return `${m}分${pad2(r)}秒`;
    }
    return `${Math.round(s)}秒`;
  }

  function fmtTime(ms) {
    const d = new Date(ms);
    return `${pad2(d.getHours())}:${pad2(d.getMinutes())}:${pad2(d.getSeconds())}`;
  }

  function fmtDateTimeShort(ms) {
    const d = new Date(ms);
    return `${pad2(d.getMonth() + 1)}-${pad2(d.getDate())} ${pad2(d.getHours())}:${pad2(d.getMinutes())}`;
  }

  function fmtDateTimeFull(ms) {
    const d = new Date(ms);
    return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())} ${fmtTime(ms)}`;
  }

  function valueClass(v) {
    const n = num(Number(v));
    if (n == null || n === 0) return 'flat';
    return n > 0 ? 'up' : 'down';
  }

  function esc(value) {
    return String(value ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function clamp(v, lo, hi) {
    return Math.min(hi, Math.max(lo, v));
  }

  // ====================================================================== 应用状态

  let state = null;
  let liveMetrics = null;
  let livePrice = null;
  let liveTickT = 0;
  let lastAppliedTickT = 0;
  /** @type {Array<{t:number,p:number}>} */
  let pricePoints = [];
  let chartRangeSec = 60;
  let chartLayout = null;
  let hoverMouse = null;
  let chartRaf = 0;

  let formInitialized = false;
  let formDirty = false;
  let formBusy = false;
  let manualBusy = false;
  let resetBusy = false;

  const seenAlerts = new Set();
  let lastAlertSig = '';
  let lastTradeSig = '';
  let manualButtonsWired = false;

  // 语音 / 警报音
  const VOICE_KEY = 'btc-radar-voice-enabled-v1';
  let voiceEnabled = true;
  let audioUnlocked = false;
  let audioCtx = null;
  let pendingSpeech = null;
  let burstTimer = null;
  let titleTimer = null;
  let titleLockUntil = 0;
  let previewSide = 'UP';

  try {
    voiceEnabled = localStorage.getItem(VOICE_KEY) !== '0';
  } catch {
    voiceEnabled = true;
  }

  // ====================================================================== 音频与语音

  function saveVoicePref() {
    try {
      localStorage.setItem(VOICE_KEY, voiceEnabled ? '1' : '0');
    } catch {
      /* ignore */
    }
  }

  function updateVoiceButton() {
    const btn = $('voiceBtn');
    const text = $('voiceBtnText');
    if (!btn || !text) return;
    btn.classList.toggle('on', voiceEnabled && audioUnlocked);
    btn.classList.toggle('off', !voiceEnabled);
    btn.setAttribute('aria-pressed', String(voiceEnabled));
    if (!voiceEnabled) text.textContent = '语音已关闭';
    else if (!audioUnlocked) text.textContent = '开启语音';
    else text.textContent = '语音已开启';
    btn.title = voiceEnabled
      ? audioUnlocked
        ? '语音与警报音已开启，点击关闭'
        : '点击开启语音播报与警报音'
      : '语音与警报音已关闭，点击开启';
  }

  function getAudioContext() {
    if (audioCtx) return audioCtx;
    const AC = window.AudioContext || window.webkitAudioContext;
    if (!AC) return null;
    try {
      audioCtx = new AC();
    } catch {
      audioCtx = null;
    }
    return audioCtx;
  }

  function loadSpeechVoices() {
    if (!('speechSynthesis' in window)) return;
    try {
      window.speechSynthesis.getVoices();
    } catch {
      /* ignore */
    }
  }

  function pickChineseVoice() {
    if (!('speechSynthesis' in window)) return null;
    let voices = [];
    try {
      voices = window.speechSynthesis.getVoices() || [];
    } catch {
      return null;
    }
    if (!voices.length) return null;
    const preferredNames = /Xiaoxiao|Yunxi|Yunyang|Xiaoyi|Huihui|Tingting|Yaoyao|Kangkang|Chinese|Mandarin|普通话/i;
    return (
      voices.find((v) => /^zh[-_]CN/i.test(v.lang) && preferredNames.test(v.name)) ||
      voices.find((v) => /^zh[-_]CN/i.test(v.lang)) ||
      voices.find((v) => /^zh/i.test(v.lang)) ||
      null
    );
  }

  async function unlockAudio() {
    if (!audioUnlocked) {
      try {
        const ctx = getAudioContext();
        if (ctx && ctx.state === 'suspended') await ctx.resume();
      } catch {
        /* 音频上下文恢复失败时仍然允许语音合成尝试播放 */
      }
      audioUnlocked = true;
      const hint = $('audioHint');
      if (hint) hint.hidden = true;
      updateVoiceButton();
      if (pendingSpeech) {
        const pending = pendingSpeech;
        pendingSpeech = null;
        if (voiceEnabled && Date.now() - pending.at < 20000) {
          playSiren(pending.side);
          speak(pending.text);
        }
      }
    } else {
      try {
        if (audioCtx && audioCtx.state === 'suspended') await audioCtx.resume();
      } catch {
        /* ignore */
      }
    }
  }

  function speak(text) {
    if (!voiceEnabled || !('speechSynthesis' in window)) return;
    try {
      const synth = window.speechSynthesis;
      const utter = new SpeechSynthesisUtterance(text);
      const voice = pickChineseVoice();
      if (voice) utter.voice = voice;
      utter.lang = 'zh-CN';
      utter.rate = 1.1;
      utter.pitch = 1.02;
      utter.volume = 1;
      synth.cancel();
      synth.speak(utter);
    } catch {
      /* 某些浏览器在没有语音包时会抛错，忽略即可，视觉警报和警报音仍在 */
    }
  }

  function stopSpeech() {
    if (!('speechSynthesis' in window)) return;
    try {
      window.speechSynthesis.cancel();
    } catch {
      /* ignore */
    }
  }

  function playSiren(side) {
    if (!voiceEnabled) return;
    const ctx = getAudioContext();
    if (!ctx || ctx.state !== 'running') return;
    try {
      const start = ctx.currentTime;
      const master = ctx.createGain();
      master.gain.value = 0.9;
      master.connect(ctx.destination);

      const filter = ctx.createBiquadFilter();
      filter.type = 'lowpass';
      filter.frequency.value = 2400;

      const gain = ctx.createGain();
      const osc = ctx.createOscillator();
      osc.type = 'triangle';
      osc.connect(filter);
      filter.connect(gain);
      gain.connect(master);

      const pulseDur = 0.23;
      const gap = 0.09;
      const cycles = 3;
      gain.gain.setValueAtTime(0.0001, start);
      for (let i = 0; i < cycles; i += 1) {
        const t0 = start + i * (pulseDur + gap);
        const up = side === 'UP';
        const f1 = up ? (i % 2 === 0 ? 620 : 750) : i % 2 === 0 ? 830 : 660;
        const f2 = up ? (i % 2 === 0 ? 990 : 1120) : i % 2 === 0 ? 470 : 370;
        osc.frequency.setValueAtTime(f1, t0);
        osc.frequency.exponentialRampToValueAtTime(f2, t0 + pulseDur);
        gain.gain.setValueAtTime(0.0001, t0);
        gain.gain.exponentialRampToValueAtTime(0.24, t0 + 0.018);
        gain.gain.setValueAtTime(0.24, t0 + pulseDur - 0.035);
        gain.gain.exponentialRampToValueAtTime(0.0001, t0 + pulseDur);
      }
      osc.start(start);
      osc.stop(start + cycles * (pulseDur + gap) + 0.03);
    } catch {
      /* ignore */
    }
  }

  function speechText(alert, preview = false) {
    const isUp = alert.side === 'UP';
    const dir = isUp ? '急涨' : '急跌';
    const verb = isUp ? '上涨' : '下跌';
    const mag = Math.abs(Number(alert.pct) || 0).toFixed(2);
    const strength = alert.strength === 'extreme' ? '极强信号，' : alert.strength === 'strong' ? '强信号，' : '';
    const intro = preview ? '语音试听。' : '注意，';
    const pricePart = alert.price != null ? `，现价${Math.round(Number(alert.price))}美元。` : '。';
    return `${intro}${strength}比特币${dir}！${alert.windowSec}秒内${verb}百分之${mag}${pricePart}`;
  }

  function actionInfo(alert) {
    const up = alert.side === 'UP';
    switch (alert.action) {
      case 'OPENED':
        return { text: up ? '已追高做多' : '已追空做空', cls: up ? 'open' : 'close' };
      case 'REVERSED':
        return { text: up ? '已平旧仓 · 追高做多' : '已平旧仓 · 追空做空', cls: 'warn' };
      case 'SKIPPED_SAME_DIRECTION':
        return { text: '已持同向仓位，未加仓', cls: 'skip' };
      case 'AUTO_DISABLED':
        return { text: '全自动追高追空已关闭', cls: 'skip' };
      case 'INSUFFICIENT_BALANCE':
        return { text: '保证金不足，未开仓', cls: 'warn' };
      case 'OPEN_FAILED':
        return { text: '开仓失败', cls: 'warn' };
      default:
        return { text: '--', cls: 'skip' };
    }
  }

  function refreshTitle() {
    if (Date.now() < titleLockUntil) return;
    document.title =
      livePrice != null ? `${fmtPrice(livePrice)} · 急涨急跌雷达` : '急涨急跌雷达 · BTCUSDT 模拟合约';
  }

  function presentAlert(alert, { preview = false } = {}) {
    if (!alert) return;
    const isUp = alert.side === 'UP';
    const side = isUp ? 'up' : 'down';
    const burst = $('alertBurst');
    if (!burst) return;

    $('burstTitle').textContent = `${preview ? '语音试听 · ' : ''}${isUp ? '急涨警报' : '急跌警报'}`;
    $('burstStrength').textContent = preview ? '试听演示' : STRENGTH_LABELS[alert.strength] || '明显异动';
    $('burstPct').textContent = fmtPct(alert.side === 'DOWN' ? -Math.abs(Number(alert.pct) || 0) : Math.abs(Number(alert.pct) || 0));
    $('burstWindow').textContent = `${alert.windowSec} 秒内`;
    $('burstIcon').textContent = isUp ? '▲' : '▼';
    const metaParts = ['BTCUSDT'];
    metaParts.push(`现价 ${alert.price != null ? fmtPrice(alert.price) : '--'}`);
    metaParts.push(alert.volumeRatio != null ? `量能 ${Number(alert.volumeRatio).toFixed(2)}×` : '量能 --');
    metaParts.push(alert.takerBuyRatio != null ? `主动买盘 ${(Number(alert.takerBuyRatio) * 100).toFixed(0)}%` : '主动买盘 --');
    $('burstMeta').textContent = metaParts.join(' · ');
    $('burstAction').textContent = preview
      ? '仅试听语音与警报音，不会触发模拟下单'
      : actionInfo(alert).text;

    burst.classList.remove('up', 'down', 'show');
    burst.classList.add(side);
    // 强制重排，让连续警报也能重新触发过渡动画
    void burst.offsetWidth;
    burst.classList.add('show');

    const edge = $('edgeFlash');
    if (edge) {
      edge.classList.remove('up', 'down', 'active');
      void edge.offsetWidth;
      edge.classList.add(side, 'active');
    }

    clearTimeout(burstTimer);
    burstTimer = setTimeout(() => burst.classList.remove('show'), preview ? 5200 : 7600);

    // 标签页标题闪烁
    titleLockUntil = Date.now() + 9000;
    document.title = `${isUp ? '▲ 急涨' : '▼ 急跌'} ${fmtPct(alert.side === 'DOWN' ? -Math.abs(Number(alert.pct) || 0) : Math.abs(Number(alert.pct) || 0))} · 雷达警报`;
    clearTimeout(titleTimer);
    titleTimer = setTimeout(() => {
      titleLockUntil = 0;
      refreshTitle();
    }, 9000);

    // 语音与警报音
    if (voiceEnabled) {
      const text = speechText(alert, preview);
      if (!audioUnlocked) {
        pendingSpeech = { text, side: alert.side, at: Date.now() };
      } else {
        playSiren(alert.side);
        speak(text);
      }
    }
  }

  function previewAlert() {
    previewSide = previewSide === 'UP' ? 'DOWN' : 'UP';
    const s = state?.settings || {};
    const threshold = Number(s.thresholdPct) || 0.25;
    const windowSec = Number(s.windowSec) || 15;
    const magnitude = Math.max(0.01, Number((threshold * 1.6).toFixed(2)));
    const signed = previewSide === 'UP' ? magnitude : -magnitude;
    const price = livePrice ?? state?.lastPrice ?? null;
    presentAlert(
      {
        id: `preview-${Date.now()}`,
        ts: Date.now(),
        side: previewSide,
        pct: signed,
        price,
        windowSec,
        thresholdPct: threshold,
        strength: 'strong',
        volumeRatio: 1.82,
        takerBuyRatio: previewSide === 'UP' ? 0.74 : 0.26,
        action: 'PREVIEW',
      },
      { preview: true },
    );
  }

  // ====================================================================== 网络请求

  async function requestJson(path, { method = 'GET', body = null } = {}) {
    const response = await fetch(path, {
      method,
      headers: body != null ? { 'Content-Type': 'application/json' } : undefined,
      body: body != null ? JSON.stringify(body) : undefined,
    });
    let data = {};
    try {
      data = await response.json();
    } catch {
      data = {};
    }
    if (!response.ok || data.ok === false) {
      const code = data.error || 'HTTP_ERROR';
      const message = ERROR_TEXT[code] || data.message || `请求失败（${response.status}）`;
      const err = new Error(message);
      err.code = code;
      err.payload = data;
      err.status = response.status;
      throw err;
    }
    return data;
  }

  function showToast(message, type = 'info', duration = 4200) {
    const stack = $('toastStack');
    if (!stack) return;
    const el = document.createElement('div');
    el.className = 'toast' + (type && type !== 'info' ? ` ${type}` : '');
    el.textContent = message;
    stack.appendChild(el);
    while (stack.children.length > 4) stack.removeChild(stack.firstElementChild);
    setTimeout(() => {
      el.classList.add('leaving');
      setTimeout(() => el.remove(), 240);
    }, duration);
  }

  // ====================================================================== 设置表单

  function updateDirtyFlag() {
    const flag = $('dirtyFlag');
    if (flag) flag.hidden = !formDirty;
  }

  function computeFormDirty() {
    if (!formInitialized || !state || !state.settings) return false;
    for (const key of SETTING_KEYS) {
      const el = formEl(key);
      if (!el) continue;
      if (key === 'autoTrade') {
        if (Boolean(el.checked) !== Boolean(state.settings[key])) return true;
      } else {
        const raw = el.value.trim();
        const v = Number(raw);
        if (raw === '' || !Number.isFinite(v) || Math.abs(v - Number(state.settings[key])) > 1e-9) return true;
      }
    }
    return false;
  }

  function formEl(key) {
    const form = $('settingsForm');
    return form && form.elements ? form.elements.namedItem(key) : null;
  }

  function syncFormFromSettings(settings) {
    if (!settings) return;
    for (const key of SETTING_KEYS) {
      const el = formEl(key);
      if (!el) continue;
      el.classList.remove('invalid');
      if (key === 'autoTrade') el.checked = Boolean(settings[key]);
      else el.value = settings[key] == null ? '' : String(settings[key]);
    }
    formDirty = false;
    updateDirtyFlag();
  }

  function initializeForm(settings) {
    formInitialized = true;
    const form = $('settingsForm');
    if (form) {
      for (const el of form.querySelectorAll('input')) el.disabled = false;
    }
    const saveBtn = $('saveSettingsBtn');
    const defaultsBtn = $('defaultsBtn');
    if (saveBtn) saveBtn.disabled = false;
    if (defaultsBtn) defaultsBtn.disabled = false;
    syncFormFromSettings(settings);
  }

  function markInvalid(el, message) {
    if (el) {
      el.classList.add('invalid');
      try {
        el.focus({ preventScroll: false });
      } catch {
        el.focus();
      }
    }
    showToast(message, 'error', 4600);
  }

  function collectFormValues() {
    const form = $('settingsForm');
    if (!form) return null;
    const out = {};
    const limits = state?.limits || {};
    for (const el of form.querySelectorAll('input')) el.classList.remove('invalid');
    for (const key of SETTING_KEYS) {
      const el = formEl(key);
      if (!el) continue;
      if (key === 'autoTrade') {
        out[key] = Boolean(el.checked);
        continue;
      }
      const raw = el.value.trim();
      const rule = limits[key] || {};
      const label = rule.label || key;
      if (raw === '') {
        markInvalid(el, `请填写「${label}」`);
        return null;
      }
      const v = Number(raw);
      if (!Number.isFinite(v)) {
        markInvalid(el, `「${label}」需要是有效数字`);
        return null;
      }
      if (Number.isFinite(rule.min) && v < rule.min) {
        markInvalid(el, `「${label}」需不低于 ${rule.min}${rule.unit || ''}`);
        return null;
      }
      if (Number.isFinite(rule.max) && v > rule.max) {
        markInvalid(el, `「${label}」需不高于 ${rule.max}${rule.unit || ''}`);
        return null;
      }
      if (rule.integer && !Number.isInteger(v)) {
        markInvalid(el, `「${label}」需要是整数`);
        return null;
      }
      out[key] = v;
    }
    return out;
  }

  async function saveSettings(event) {
    if (event) event.preventDefault();
    if (formBusy) return;
    if (!state) {
      showToast('正在连接本地服务，请稍后再试', 'error');
      return;
    }
    const values = collectFormValues();
    if (!values) return;
    formBusy = true;
    const btn = $('saveSettingsBtn');
    const oldText = btn ? btn.textContent : '';
    if (btn) {
      btn.disabled = true;
      btn.textContent = '保存中…';
    }
    try {
      const data = await requestJson('/api/settings', { method: 'POST', body: values });
      formDirty = false;
      if (data.state) {
        syncFormFromSettings(data.state.settings);
        applyState(data.state);
      } else {
        syncFormFromSettings(data.settings);
        updateDirtyFlag();
      }
      showToast('参数已保存并生效', 'up');
    } catch (err) {
      if (err && err.payload && err.payload.state) {
        applyState(err.payload.state);
      }
      showToast(err.message || '保存参数失败', 'error', 5000);
    } finally {
      formBusy = false;
      if (btn) {
        btn.disabled = false;
        btn.textContent = oldText || '保存并生效';
      }
    }
  }

  function restoreDefaults() {
    if (!state || !state.defaults) return;
    for (const key of SETTING_KEYS) {
      const el = formEl(key);
      if (!el) continue;
      el.classList.remove('invalid');
      if (key === 'autoTrade') el.checked = Boolean(state.defaults[key]);
      else el.value = String(state.defaults[key]);
    }
    formDirty = computeFormDirty();
    updateDirtyFlag();
    if (formDirty) showToast('已填入默认参数，点击「保存并生效」后应用');
    else showToast('当前已是默认参数');
  }

  // ====================================================================== 交易操作

  function manualBusyUpdate() {
    const busy = manualBusy || !state || Boolean(state.position) || livePrice == null || !formInitialized;
    for (const id of ['manualLongBtn', 'manualShortBtn']) {
      const btn = $(id);
      if (!btn) continue;
      btn.disabled = busy;
      btn.title = state && state.position ? '当前已有持仓，请先平仓' : livePrice == null ? '等待行情' : '';
    }
  }

  async function manualOpen(side) {
    if (manualBusy) return;
    manualBusy = true;
    manualBusyUpdate();
    try {
      const data = await requestJson('/api/trade/open', { method: 'POST', body: { side } });
      if (data.state) applyState(data.state);
    } catch (err) {
      if (err && err.payload && err.payload.state) applyState(err.payload.state);
      showToast(err.message || '开仓失败', 'error', 4500);
    } finally {
      manualBusy = false;
      manualBusyUpdate();
    }
  }

  async function closePosition() {
    if (manualBusy) return;
    manualBusy = true;
    manualBusyUpdate();
    const btn = $('closePositionBtn');
    if (btn) {
      btn.disabled = true;
      btn.textContent = '平仓中…';
    }
    try {
      const data = await requestJson('/api/trade/close', { method: 'POST' });
      if (data.state) applyState(data.state);
    } catch (err) {
      if (err && err.payload && err.payload.state) applyState(err.payload.state);
      showToast(err.message || '平仓失败', 'error', 4500);
    } finally {
      manualBusy = false;
      manualBusyUpdate();
    }
  }

  function openResetDialog() {
    const dialog = $('resetDialog');
    if (!dialog) return;
    const input = $('resetBalance');
    if (input) {
      input.value = String(state?.account?.initialBalance ?? 10000);
      input.classList.remove('invalid');
    }
    if (typeof dialog.showModal === 'function') dialog.showModal();
    else dialog.setAttribute('open', '');
    setTimeout(() => {
      try {
        input && input.focus();
        input && input.select();
      } catch {
        /* ignore */
      }
    }, 40);
  }

  function closeResetDialog() {
    const dialog = $('resetDialog');
    if (!dialog) return;
    if (typeof dialog.close === 'function') dialog.close();
    else dialog.removeAttribute('open');
  }

  async function confirmReset() {
    if (resetBusy) return;
    const input = $('resetBalance');
    const limits = state?.initialBalanceLimits || { min: 100, max: 100000000 };
    const value = Number(input ? input.value : NaN);
    if (!Number.isFinite(value) || value < limits.min || value > limits.max) {
      if (input) {
        input.classList.add('invalid');
        input.focus();
      }
      showToast(`初始资金需在 ${fmtNum(limits.min, 0)}–${fmtNum(limits.max, 0)} USDT 之间`, 'error');
      return;
    }
    resetBusy = true;
    const btn = $('resetConfirmBtn');
    if (btn) {
      btn.disabled = true;
      btn.textContent = '重置中…';
    }
    try {
      const data = await requestJson('/api/account/reset', {
        method: 'POST',
        body: { initialBalance: value },
      });
      if (data.state) applyState(data.state);
      closeResetDialog();
      showToast(`模拟账户已重置，初始资金 ${fmtNum(value, 2)} USDT`, 'up');
    } catch (err) {
      if (input) input.classList.add('invalid');
      if (err && err.payload && err.payload.state) applyState(err.payload.state);
      showToast(err.message || '重置账户失败', 'error', 5000);
    } finally {
      resetBusy = false;
      if (btn) {
        btn.disabled = false;
        btn.textContent = '确认重置';
      }
    }
  }

  // ====================================================================== 行情状态 / 渲染

  function feedDisplay(feed) {
    const label = feed?.label || '币安';
    switch (feed?.state) {
      case 'live':
        return { state: 'live', text: label };
      case 'probing':
        return { state: 'probing', text: '探测行情通道' };
      case 'connecting':
        return { state: 'connecting', text: `连接${label}` };
      case 'fallback':
        return { state: 'fallback', text: `${label} · 轮询` };
      case 'reconnecting':
        return { state: 'reconnecting', text: `${label} · 重连中` };
      case 'offline':
        return { state: 'offline', text: '行情离线' };
      case 'stopped':
        return { state: 'stopped', text: '行情已停止' };
      case 'idle':
        return { state: 'idle', text: '准备行情通道' };
      case 'disabled':
        return { state: 'disabled', text: '行情未启用' };
      default:
        return { state: 'probing', text: '连接币安行情' };
    }
  }

  function updateFeedUI() {
    const feed = state?.feed;
    const display = feedDisplay(feed);
    const pill = $('feedPill');
    const text = $('feedText');
    if (pill) pill.dataset.state = display.state;
    if (text) text.textContent = display.text;
    if (pill) {
      const bits = [];
      if (feed?.symbol) bits.push(feed.symbol);
      if (feed?.sourceId) bits.push(feed.sourceId);
      if (feed?.wsLive != null) bits.push(feed.wsLive ? 'WebSocket 实时' : 'REST 轮询 / 重连中');
      if (feed?.error) bits.push(feed.error);
      pill.title = bits.length ? bits.join(' · ') : '行情通道状态';
    }
    const sourceTag = $('priceSourceTag');
    if (sourceTag) sourceTag.textContent = feed?.label || '币安行情';
  }

  function updateHeaderPrice(price) {
    const top = $('topPrice');
    if (top) top.textContent = price != null ? fmtPrice(price) : '--';
    const topPct = $('topChange24');
    const pct = num(Number(state?.market?.pct24));
    if (topPct) {
      topPct.textContent = pct != null ? fmtPct(pct) : '--';
      topPct.classList.remove('up', 'down', 'flat');
      if (pct != null && pct !== 0) topPct.classList.add(pct > 0 ? 'up' : 'down');
      else if (pct === 0) topPct.classList.add('flat');
    }
    const priceEl = $('metricPrice');
    if (priceEl) priceEl.textContent = price != null ? fmtPrice(price) : '--';
  }

  function refreshTitleOnly() {
    if (livePrice != null || state) refreshTitle();
  }

  function renderMetrics() {
    if (!state) return;
    const s = state.settings;
    const threshold = Number(s.thresholdPct) || 0.25;
    const windowSec = Number(s.windowSec) || 15;
    const m = liveMetrics;
    const pct = m && Number.isFinite(m.pctWindow) ? m.pctWindow : null;
    const abs = pct == null ? 0 : Math.abs(pct);

    const windowLabel = $('metricWindowLabel');
    if (windowLabel) windowLabel.textContent = `${windowSec}秒涨跌`;

    const changeEl = $('metricChange');
    if (changeEl) {
      changeEl.textContent = pct != null ? fmtPct(pct) : '--';
      changeEl.classList.remove('up', 'down', 'flat');
      changeEl.classList.add(pct == null || pct === 0 ? 'flat' : pct > 0 ? 'up' : 'down');
    }

    const progress = $('signalProgress');
    if (progress) {
      const ratio = threshold > 0 ? Math.min(1, abs / threshold) : 0;
      progress.style.width = `${(ratio * 100).toFixed(1)}%`;
      progress.classList.toggle('down', pct != null && pct < 0);
      progress.classList.toggle('watch', pct != null && ratio < 1 && ratio >= 0.5);
    }

    const thresholdEl = $('metricThresholdText');
    if (thresholdEl) {
      if (pct == null) thresholdEl.textContent = `正在计算滚动窗口 · 阈值 ±${threshold}%`;
      else if (abs >= threshold) thresholdEl.textContent = `已触发阈值 ±${threshold}%`;
      else thresholdEl.textContent = `距触发还差 ${(threshold - abs).toFixed(2)}% · 阈值 ±${threshold}%`;
    }

    const pill = $('marketStatePill');
    if (pill) {
      const st = m?.state || 'warmup';
      pill.dataset.state = st;
      pill.textContent = STATE_PILL_LABELS[st] || '等待行情';
    }

    const change60 = $('metricChange60');
    if (change60) {
      const p60 = m && Number.isFinite(m.pct60) ? m.pct60 : null;
      change60.textContent = p60 != null ? fmtPct(p60) : '--';
      change60.classList.remove('up', 'down', 'flat');
      change60.classList.add(p60 == null || p60 === 0 ? 'flat' : p60 > 0 ? 'up' : 'down');
    }
    const sub60 = $('metricChange60Sub');
    if (sub60) {
      if (m && Number.isFinite(m.pct60)) {
        sub60.textContent = m.pct60 > 0 ? '买盘推动，短线偏强' : m.pct60 < 0 ? '卖盘主导，短线偏弱' : '短线走平';
      } else {
        sub60.textContent = '最近 60 秒';
      }
    }

    const market = state.market;
    const pct24 = market && Number.isFinite(market.pct24) ? market.pct24 : null;
    const change24 = $('metricChange24');
    if (change24) {
      change24.textContent = pct24 != null ? fmtPct(pct24) : '--';
      change24.classList.remove('up', 'down', 'flat');
      change24.classList.add(pct24 == null || pct24 === 0 ? 'flat' : pct24 > 0 ? 'up' : 'down');
    }
    const tag = $('metricVolumeTag');
    if (tag) tag.textContent = `24h成交 ${fmtCompact(market?.quoteVolume24)}`;
    const range = $('metric24Range');
    if (range) {
      range.textContent =
        market && market.high24 != null && market.low24 != null
          ? `高 ${fmtPrice(market.high24)} · 低 ${fmtPrice(market.low24)}`
          : '高 -- · 低 --';
    }
    const metricRange = $('metricRange');
    if (metricRange) {
      metricRange.textContent =
        market && market.high24 != null && market.low24 != null
          ? `24h 高 ${fmtPrice(market.high24)} · 低 ${fmtPrice(market.low24)}`
          : '24h 高 -- · 低 --';
    }
  }

  function renderLegends() {
    if (!state) return;
    const s = state.settings;
    const threshold = $('thresholdLegend');
    const windowEl = $('windowLegend');
    if (threshold) threshold.textContent = `±${Number(s.thresholdPct)}%`;
    if (windowEl) windowEl.textContent = String(s.windowSec);
    const sub = $('chartSub');
    if (sub) sub.textContent = `最近 ${chartRangeSec === 60 ? '60 秒' : chartRangeSec === 180 ? '3 分钟' : '5 分钟'} · 逐笔成交`;
  }

  function renderEngineBadge() {
    if (!state) return;
    const badge = $('engineBadge');
    if (!badge) return;
    const on = Boolean(state.settings.autoTrade);
    badge.textContent = on ? '全自动运行中' : '全自动已关闭';
    badge.classList.toggle('off', !on);
    badge.title = on
      ? '上涨信号追高做多，下跌信号追空做空；无需手动操作'
      : '全自动追高追空已关闭，可在右侧重新开启';
    const details = $('manualDetails');
    if (details && !on) details.open = true;
  }

  function updateManualButtons() {
    manualBusyUpdate();
  }

  function livePosition() {
    const pos = state?.position;
    if (!pos) return null;
    const mark = livePrice ?? pos.markPrice ?? pos.entryPrice;
    const diff = pos.side === 'LONG' ? mark - pos.entryPrice : pos.entryPrice - mark;
    const unrealized = diff * pos.qty;
    const roiPct = pos.margin > 0 ? (unrealized / pos.margin) * 100 : 0;
    const elapsedSec = Math.max(0, (Date.now() - pos.openedAt) / 1000);
    const maxHold = Number(pos.maxHoldSec) || 0;
    const holdPct = maxHold > 0 ? clamp((elapsedSec / maxHold) * 100, 0, 100) : 0;
    return { ...pos, mark, unrealized, roiPct, elapsedSec, maxHold, holdPct };
  }

  function renderPosition() {
    const body = $('positionBody');
    const sub = $('positionSub');
    if (!body || !state) return;
    const pos = livePosition();
    if (!pos) {
      if (sub) sub.textContent = '空仓';
      const s = state.settings;
      const hint = s.autoTrade
        ? `全自动追高追空已开启：涨了按 <b>${esc(fmtNum(s.marginPerTrade, 0))} USDT × ${esc(s.leverage)}x</b> 追高做多，跌了追空做空；已有旧仓时先平旧仓，再按新信号方向开仓。`
        : '全自动追高追空已关闭：可在「全自动追高追空」中重新开启；需要临时自己开仓时，展开「手动干预（可选）」。';
      body.innerHTML = `
        <div class="pos-empty">
          <div class="radar" aria-hidden="true"><span></span><i></i></div>
          <div class="pos-empty-text">
            <div class="pos-empty-title">当前空仓，等待信号</div>
            <div class="pos-empty-sub">${hint}</div>
          </div>
        </div>`;
      return;
    }

    const up = pos.side === 'LONG';
    const pnlClass = valueClass(pos.unrealized);
    const sideText = up ? '做多' : '做空';
    const triggerText = pos.trigger === 'manual' ? '手动开仓' : '全自动追高追空';
    if (sub) sub.textContent = `${sideText} · ${fmtPrice(pos.entryPrice)} · ${pos.leverage}x`;
    const tpText = pos.tpPrice != null ? fmtPrice(pos.tpPrice) : '未设置';
    const slText = pos.slPrice != null ? fmtPrice(pos.slPrice) : '未设置';
    const holdHtml =
      pos.maxHold > 0
        ? `<div class="hold">
             <div class="hold-label"><span>持仓时间 <b>${fmtDuration(pos.elapsedSec)}</b> / 最长 <b>${fmtDuration(pos.maxHold)}</b></span><span>${Math.round(pos.holdPct)}%</span></div>
             <div class="hold-track"><span style="width:${pos.holdPct.toFixed(1)}%"></span></div>
           </div>`
        : `<div class="hold">
             <div class="hold-label"><span>持仓时间 <b>${fmtDuration(pos.elapsedSec)}</b> · 不设超时</span></div>
             <div class="hold-track"><span style="width:0%"></span></div>
           </div>`;

    body.innerHTML = `
      <div class="pos-top">
        <div class="pos-side">
          <span class="side-chip ${up ? 'long' : 'short'}">${sideText}</span>
          <span class="lev-chip">${esc(pos.leverage)}x</span>
          <span class="pos-trigger">${triggerText}</span>
        </div>
        <div class="pos-pnl">
          <div class="pos-pnl-value ${pnlClass}">${fmtSigned(pos.unrealized, 2)}</div>
          <div class="pos-pnl-sub">未实现盈亏 (USDT) · ${fmtPct(pos.roiPct, 2)}</div>
        </div>
      </div>
      <div class="pos-grid">
        <div class="pos-cell"><span class="cell-label">开仓价</span><span class="cell-value">${fmtPrice(pos.entryPrice)}</span></div>
        <div class="pos-cell"><span class="cell-label">最新价</span><span class="cell-value">${fmtPrice(pos.mark)}</span></div>
        <div class="pos-cell"><span class="cell-label">数量 (BTC)</span><span class="cell-value">${fmtQty(pos.qty)}</span></div>
        <div class="pos-cell"><span class="cell-label">保证金 (USDT)</span><span class="cell-value">${fmtNum(pos.margin, 2)}</span></div>
        <div class="pos-cell"><span class="cell-label">名义价值 (USDT)</span><span class="cell-value">${fmtNum(pos.notional, 2)}</span></div>
        <div class="pos-cell"><span class="cell-label">强平价</span><span class="cell-value">${fmtPrice(pos.liqPrice)}</span></div>
        <div class="pos-cell"><span class="cell-label">止盈价</span><span class="cell-value ${pos.tpPrice != null ? 'up' : ''}">${tpText}</span></div>
        <div class="pos-cell"><span class="cell-label">止损价</span><span class="cell-value ${pos.slPrice != null ? 'down' : ''}">${slText}</span></div>
      </div>
      <div class="pos-footer">
        ${holdHtml}
        <button class="btn btn-close" type="button" id="closePositionBtn">市价平仓</button>
      </div>`;
  }

  function liveAccount() {
    if (!state) return null;
    const acc = state.account;
    const pos = state.position;
    if (!pos || livePrice == null) return acc;
    const diff = pos.side === 'LONG' ? livePrice - pos.entryPrice : pos.entryPrice - livePrice;
    const unrealized = diff * pos.qty;
    const equity = acc.balance + pos.margin + unrealized;
    const totalPnl = equity - acc.initialBalance;
    return {
      ...acc,
      equity,
      unrealizedPnl: unrealized,
      totalPnl,
      totalPnlPct: acc.initialBalance > 0 ? (totalPnl / acc.initialBalance) * 100 : 0,
    };
  }

  function setText(id, text) {
    const el = $(id);
    if (el) el.textContent = text;
  }

  function renderAccount() {
    if (!state) return;
    const acc = liveAccount();
    const stats = state.stats;
    const initial = Number(acc.initialBalance) || 0;

    setText('accountEquity', fmtNum(acc.equity, 2));
    const totalEl = $('accountTotalPnl');
    if (totalEl) {
      totalEl.textContent = `总盈亏 ${fmtSigned(acc.totalPnl, 2)} USDT (${fmtPct(acc.totalPnlPct, 2)})`;
      totalEl.classList.remove('up', 'down', 'flat');
      totalEl.classList.add(valueClass(acc.totalPnl));
    }

    setText('statBalance', fmtNum(acc.balance, 2));
    setText('statMargin', `保证金占用 ${fmtNum(acc.marginUsed, 2)}`);

    const realizedEl = $('statRealized');
    if (realizedEl) {
      realizedEl.textContent = fmtSigned(acc.realizedPnl, 2);
      realizedEl.classList.remove('up', 'down', 'flat');
      realizedEl.classList.add(valueClass(acc.realizedPnl));
    }

    setText('statFees', fmtNum(acc.fees, 2));
    setText('statFeesSub', `单边 ${state.settings.feeRatePct}%`);
    setText('statTrades', String(stats.tradeCount));
    setText('statTradesSub', `胜 ${stats.wins} · 负 ${stats.losses}`);
    setText('statWinRate', stats.tradeCount > 0 ? `${Number(stats.winRate).toFixed(1)}%` : '--');
    setText(
      'statProfitFactor',
      stats.tradeCount > 0 ? (stats.profitFactor === null ? '∞' : Number(stats.profitFactor).toFixed(2)) : '--',
    );
    const ddValue = Number(acc.maxDrawdownAbs) || 0;
    const ddEl = $('statDrawdown');
    if (ddEl) {
      ddEl.textContent = ddValue > 0 ? `-${fmtNum(ddValue, 2)}` : '0.00';
      ddEl.classList.remove('up', 'down', 'flat');
      ddEl.classList.add(ddValue > 0 ? 'down' : 'flat');
    }
    setText('statDrawdownSub', `${Number(acc.maxDrawdownPct || 0).toFixed(2)}% · 从峰值回落`);
    setText('statAvgHold', stats.tradeCount > 0 ? fmtHold(stats.avgHoldSec) : '--');
    setText('statAvgHoldSub', `最佳 ${stats.bestTrade == null ? '--' : fmtSigned(stats.bestTrade, 2)}`);
    const exportLink = $('exportLink');
    if (exportLink) {
      exportLink.title = stats.tradeCount > 0 ? `导出 ${state.stats.tradeCount} 笔成交记录` : '暂无成交记录可导出';
    }
    void initial;
  }

  function renderHero() {
    if (!state) return;
    const acc = liveAccount();
    const stats = state.stats;
    const board = $('pnlBoard');
    const totalPnl = Number(acc.totalPnl) || 0;
    const totalClass = valueClass(totalPnl);

    if (board) {
      board.classList.remove('up', 'down');
      if (totalPnl > 0) board.classList.add('up');
      else if (totalPnl < 0) board.classList.add('down');
    }

    const big = $('heroTotalPnl');
    if (big) {
      big.textContent = fmtSigned(totalPnl, 2);
      big.classList.remove('up', 'down', 'flat');
      big.classList.add(totalClass);
    }
    const chip = $('heroTotalPnlPct');
    if (chip) {
      chip.textContent = fmtPct(acc.totalPnlPct, 2);
      chip.classList.remove('up', 'down', 'flat');
      chip.classList.add(totalClass);
    }
    setText('heroEquity', `总权益 ${fmtNum(acc.equity, 2)} USDT`);

    const realized = $('heroRealized');
    if (realized) {
      realized.textContent = fmtSigned(acc.realizedPnl, 2);
      realized.classList.remove('up', 'down', 'flat');
      realized.classList.add(valueClass(acc.realizedPnl));
    }
    const unrealized = $('heroUnrealized');
    if (unrealized) {
      unrealized.textContent = fmtSigned(acc.unrealizedPnl, 2);
      unrealized.classList.remove('up', 'down', 'flat');
      unrealized.classList.add(valueClass(acc.unrealizedPnl));
    }
    setText('heroFees', fmtNum(acc.fees, 2));

    const s = state.settings;
    const at = $('heroAutoStatus');
    if (at) at.classList.toggle('off', !s.autoTrade);
    setText('heroAutoTitle', s.autoTrade ? '全自动追高追空运行中' : '全自动追高追空已关闭');
    setText(
      'heroAutoDesc',
      s.autoTrade ? '涨了追高做多 · 跌了追空做空 · 无需手动操作' : '打开全自动追高追空后，涨了做多 / 跌了做空',
    );

    const posEl = $('heroPosition');
    if (posEl) {
      const pos = livePosition();
      if (pos) {
        const up = pos.side === 'LONG';
        const cls = valueClass(pos.unrealized);
        posEl.innerHTML = `<span class="hp-label">当前持${up ? '多' : '空'} ${esc(fmtQty(pos.qty))} BTC @ ${esc(fmtPrice(pos.entryPrice))} · 浮动盈亏</span><b class="${cls}">${esc(fmtSigned(pos.unrealized, 2))} USDT (${esc(fmtPct(pos.roiPct, 2))})</b>`;
        posEl.title = `当前持仓：${up ? '做多' : '做空'} ${pos.leverage}x，${pos.trigger === 'manual' ? '手动开仓' : '全自动追高追空'}`;
      } else if (s.autoTrade) {
        posEl.innerHTML = `<span class="hp-label">当前空仓 · 等待 ${esc(s.windowSec)} 秒内 ±${esc(s.thresholdPct)}% 的暴涨/暴跌信号，出现后自动买入</span>`;
        posEl.title = '';
      } else {
        posEl.innerHTML = '<span class="hp-label">当前空仓 · 全自动追高追空已关闭，可在右侧重新开启</span>';
        posEl.title = '';
      }
    }

    setText('heroWinRate', stats.tradeCount > 0 ? `${Number(stats.winRate).toFixed(1)}%` : '--');
    setText('heroTradeCount', String(stats.tradeCount));
    const ddEl = $('heroDrawdown');
    if (ddEl) {
      const dd = Number(acc.maxDrawdownAbs) || 0;
      ddEl.textContent = dd > 0 ? `-${fmtNum(dd, 2)}` : '0.00';
      ddEl.classList.remove('up', 'down', 'flat');
      ddEl.classList.add(dd > 0 ? 'down' : 'flat');
    }
    setText(
      'heroProfitFactor',
      stats.tradeCount > 0 ? (stats.profitFactor === null ? '∞' : Number(stats.profitFactor).toFixed(2)) : '--',
    );
  }

  function emptyRadarHtml(subText) {
    return `
      <div class="radar-empty">
        <div class="radar" aria-hidden="true"><span></span><i></i></div>
        <div class="empty-title">正在扫描明显异动</div>
        <div class="empty-sub" id="alertEmptySub">${esc(subText)}</div>
      </div>`;
  }

  function alertEmptySubText() {
    if (!state) return '等待行情参数…';
    const s = state.settings;
    return `${s.windowSec} 秒内涨跌超过 ±${s.thresholdPct}% 即触发警报；点击右侧「试听语音」可预览警报效果`;
  }

  function renderAlerts() {
    if (!state) return;
    const list = $('alertList');
    const count = $('alertCount');
    if (!list) return;
    const alerts = Array.isArray(state.alerts) ? state.alerts : [];
    if (count) count.textContent = alerts.length >= 100 ? '最近 100 条' : `${alerts.length} 条`;
    const sig = `${alerts[0]?.id || 'none'}:${alerts.length}`;
    if (sig === lastAlertSig) {
      const sub = $('alertEmptySub');
      if (sub) sub.textContent = alertEmptySubText();
      return;
    }
    lastAlertSig = sig;
    if (!alerts.length) {
      list.innerHTML = emptyRadarHtml(alertEmptySubText());
      return;
    }
    list.innerHTML = alerts
      .map((a) => {
        const isUp = a.side === 'UP';
        const action = actionInfo(a);
        const strengthClass = a.strength === 'extreme' ? ' extreme' : '';
        const strengthHtml =
          a.strength === 'strong' || a.strength === 'extreme'
            ? `<span class="alert-strength${strengthClass}">${esc(STRENGTH_LABELS[a.strength] || '强信号')}</span>`
            : '';
        const pctText = fmtPct(isUp ? Math.abs(Number(a.pct) || 0) : -Math.abs(Number(a.pct) || 0));
        const volume = a.volumeRatio != null ? `${Number(a.volumeRatio).toFixed(2)}×` : '--';
        const taker = a.takerBuyRatio != null ? `${(Number(a.takerBuyRatio) * 100).toFixed(0)}%` : '--';
        return `
          <div class="alert-item ${isUp ? 'up' : 'down'}">
            <div class="alert-icon" aria-hidden="true">${isUp ? '▲' : '▼'}</div>
            <div class="alert-main">
              <div class="alert-top">
                <div class="alert-title">
                  <span>${isUp ? '急涨' : '急跌'}</span>
                  <span class="alert-pct">${pctText}</span>
                  ${strengthHtml}
                </div>
                <span class="alert-time" title="${esc(fmtDateTimeFull(a.ts))}">${esc(fmtTime(a.ts))}</span>
              </div>
              <div class="alert-meta">${esc(a.windowSec)}秒 · 价格 ${fmtPrice(a.price)} · 量能 ${volume} · 主动买盘 ${taker}</div>
              <div class="alert-foot">
                <span class="alert-action ${action.cls}">${esc(action.text)}</span>
              </div>
            </div>
          </div>`;
      })
      .join('');
  }

  function renderTrades() {
    if (!state) return;
    const wrap = $('tradesWrap');
    const body = $('tradesBody');
    const sub = $('tradesSub');
    if (!wrap || !body) return;
    const trades = Array.isArray(state.trades) ? state.trades : [];
    const total = state.stats.tradeCount;
    if (sub) {
      if (!total) sub.textContent = '最近 0 笔';
      else sub.textContent = trades.length < total ? `共 ${total} 笔 · 展示最近 ${trades.length} 笔` : `共 ${total} 笔`;
    }
    wrap.classList.toggle('is-empty', trades.length === 0);
    const sig = `${trades[0]?.id || 'none'}:${trades.length}`;
    if (sig === lastTradeSig) return;
    lastTradeSig = sig;
    if (!trades.length) {
      body.innerHTML = '';
      return;
    }
    body.innerHTML = trades
      .map((t) => {
        const up = t.side === 'LONG';
        const cls = valueClass(t.netPnl);
        const reasonCls = REASON_CLASSES[t.exitReason] || '';
        return `
          <tr>
            <td class="left time-cell" title="${esc(fmtDateTimeFull(t.closedAt))}">${esc(fmtDateTimeShort(t.closedAt))}</td>
            <td class="left"><span class="side-badge ${up ? 'long' : 'short'}">${up ? '做多' : '做空'}</span></td>
            <td class="right mono">${fmtPrice(t.entryPrice)} → ${fmtPrice(t.exitPrice)}</td>
            <td class="right mono">${fmtQty(t.qty)}</td>
            <td class="right mono">${esc(t.leverage)}x</td>
            <td class="right mono">${fmtNum(t.margin, 2)}</td>
            <td class="right mono ${cls}">${fmtSigned(t.netPnl, 2)}</td>
            <td class="right mono ${cls}">${fmtPct(t.roiPct, 2)}</td>
            <td class="right"><span class="reason-badge ${reasonCls}">${esc(REASON_LABELS[t.exitReason] || t.exitReason || '--')}</span></td>
          </tr>`;
      })
      .join('');
  }

  function renderAll() {
    if (!state) return;
    updateFeedUI();
    updateHeaderPrice(livePrice ?? state.lastPrice);
    renderMetrics();
    renderLegends();
    renderEngineBadge();
    renderPosition();
    renderAccount();
    renderHero();
    renderAlerts();
    renderTrades();
    updateManualButtons();
    scheduleCharts();
  }

  // ====================================================================== 绘图

  function resizeCanvas(canvas) {
    if (!canvas) return null;
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    const cssW = canvas.clientWidth;
    const cssH = canvas.clientHeight;
    if (cssW < 2 || cssH < 2) return null;
    const bw = Math.round(cssW * dpr);
    const bh = Math.round(cssH * dpr);
    if (canvas.width !== bw || canvas.height !== bh) {
      canvas.width = bw;
      canvas.height = bh;
    }
    const ctx = canvas.getContext('2d');
    if (!ctx) return null;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    return { ctx, w: cssW, h: cssH };
  }

  function roundRectPath(ctx, x, y, w, h, r) {
    const rr = Math.min(r, w / 2, h / 2);
    ctx.beginPath();
    ctx.moveTo(x + rr, y);
    ctx.arcTo(x + w, y, x + w, y + h, rr);
    ctx.arcTo(x + w, y + h, x, y + h, rr);
    ctx.arcTo(x, y + h, x, y, rr);
    ctx.arcTo(x, y, x + w, y, rr);
    ctx.closePath();
  }

  function appendPricePoint(t, p) {
    if (!Number.isFinite(t) || !Number.isFinite(p)) return;
    if (pricePoints.length && t < pricePoints[pricePoints.length - 1].t) return;
    if (pricePoints.length && t === pricePoints[pricePoints.length - 1].t) {
      pricePoints[pricePoints.length - 1].p = p;
    } else {
      pricePoints.push({ t, p });
    }
    if (pricePoints.length > 1) {
      const cutoff = pricePoints[pricePoints.length - 1].t - 305000;
      let cut = 0;
      while (cut < pricePoints.length - 2 && pricePoints[cut].t < cutoff) cut += 1;
      if (cut > 0) pricePoints.splice(0, cut);
    }
  }

  function chartEmptyText() {
    const feedState = state?.feed?.state;
    if (feedState === 'probing' || feedState === 'idle' || !state) return '正在连接币安行情…';
    if (feedState === 'offline') return '行情暂时不可用，正在重连…';
    if (feedState === 'fallback' || feedState === 'reconnecting') return '正在采集行情…';
    return '正在采集币安成交…';
  }

  function drawPriceChart() {
    const canvas = $('priceChart');
    const emptyEl = $('chartEmpty');
    const size = resizeCanvas(canvas);
    if (!size) return;
    const { ctx, w, h } = size;
    ctx.clearRect(0, 0, w, h);

    if (pricePoints.length < 2) {
      chartLayout = null;
      if (emptyEl) {
        emptyEl.hidden = false;
        emptyEl.textContent = chartEmptyText();
      }
      return;
    }
    if (emptyEl) emptyEl.hidden = true;

    const rangeMs = chartRangeSec * 1000;
    const end = pricePoints[pricePoints.length - 1].t;
    const start = end - rangeMs;
    const P = { l: 10, r: 76, t: 14, b: 28 };
    const plotW = w - P.l - P.r;
    const plotH = h - P.t - P.b;
    if (plotW < 40 || plotH < 40) return;

    const vis = [];
    let before = null;
    for (const point of pricePoints) {
      if (point.t >= start) vis.push(point);
      else before = point;
    }
    if (!vis.length) {
      chartLayout = null;
      if (emptyEl) {
        emptyEl.hidden = false;
        emptyEl.textContent = '正在采集币安成交…';
      }
      return;
    }

    let min = Infinity;
    let max = -Infinity;
    for (const point of vis) {
      if (point.p < min) min = point.p;
      if (point.p > max) max = point.p;
    }
    if (!Number.isFinite(min) || !Number.isFinite(max)) return;
    if (min === max) {
      const pad = Math.max(min * 0.0004, 0.5);
      min -= pad;
      max += pad;
    } else {
      const pad = (max - min) * 0.14;
      min -= pad;
      max += pad;
    }

    const xOf = (t) => P.l + ((t - start) / rangeMs) * plotW;
    const yOf = (p) => P.t + ((max - p) / (max - min)) * plotH;
    chartLayout = { P, plotW, plotH, start, end, rangeMs, vis };

    const first = vis[0];
    const last = vis[vis.length - 1];
    const upTrend = last.p >= first.p;
    const color = upTrend ? '#22d39a' : '#ff5a76';
    const rgb = upTrend ? '34,211,154' : '255,90,118';

    // 横向网格与价格刻度
    ctx.font = `10px ${MONO_FONT}`;
    ctx.textBaseline = 'middle';
    ctx.textAlign = 'left';
    const gridColor = 'rgba(148, 163, 184, 0.075)';
    for (let i = 0; i <= 4; i += 1) {
      const y = P.t + (plotH * i) / 4;
      ctx.strokeStyle = gridColor;
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(P.l, Math.round(y) + 0.5);
      ctx.lineTo(P.l + plotW, Math.round(y) + 0.5);
      ctx.stroke();

      const priceValue = max - ((max - min) * i) / 4;
      ctx.fillStyle = '#5f6e84';
      ctx.fillText(fmtChartPrice(priceValue), P.l + plotW + 8, y);
    }

    // 纵向网格与时间刻度
    for (let i = 0; i <= 4; i += 1) {
      const x = P.l + (plotW * i) / 4;
      ctx.strokeStyle = 'rgba(148, 163, 184, 0.055)';
      ctx.beginPath();
      ctx.moveTo(Math.round(x) + 0.5, P.t);
      ctx.lineTo(Math.round(x) + 0.5, P.t + plotH);
      ctx.stroke();

      const timeValue = start + (rangeMs * i) / 4;
      ctx.fillStyle = '#5f6e84';
      ctx.textAlign = i === 0 ? 'left' : i === 4 ? 'right' : 'center';
      ctx.textBaseline = 'top';
      ctx.fillText(fmtTime(timeValue), x, P.t + plotH + 9);
    }

    // 裁剪绘图区，防止超出边界的线段覆盖坐标标签
    ctx.save();
    ctx.beginPath();
    ctx.rect(P.l, P.t, plotW, plotH);
    ctx.clip();

    const line = before ? [before, ...vis] : vis.slice();

    // 面积渐变
    if (line.length >= 2) {
      const grad = ctx.createLinearGradient(0, P.t, 0, P.t + plotH);
      grad.addColorStop(0, `rgba(${rgb}, 0.24)`);
      grad.addColorStop(1, `rgba(${rgb}, 0)`);
      ctx.beginPath();
      ctx.moveTo(xOf(line[0].t), yOf(line[0].p));
      for (let i = 1; i < line.length; i += 1) ctx.lineTo(xOf(line[i].t), yOf(line[i].p));
      ctx.lineTo(xOf(line[line.length - 1].t), P.t + plotH);
      ctx.lineTo(xOf(line[0].t), P.t + plotH);
      ctx.closePath();
      ctx.fillStyle = grad;
      ctx.fill();
    }

    // 持仓参考线
    const pos = state?.position;
    if (pos) {
      const yEntry = yOf(pos.entryPrice);
      if (yEntry >= P.t && yEntry <= P.t + plotH) {
        ctx.save();
        ctx.setLineDash([4, 4]);
        ctx.strokeStyle = 'rgba(243, 181, 74, 0.62)';
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.moveTo(P.l, yEntry);
        ctx.lineTo(P.l + plotW, yEntry);
        ctx.stroke();
        ctx.restore();
      }
      if (pos.tpPrice != null) {
        const yTp = yOf(pos.tpPrice);
        if (yTp >= P.t && yTp <= P.t + plotH) {
          ctx.save();
          ctx.setLineDash([2, 4]);
          ctx.strokeStyle = 'rgba(34, 211, 154, 0.32)';
          ctx.lineWidth = 1;
          ctx.beginPath();
          ctx.moveTo(P.l, yTp);
          ctx.lineTo(P.l + plotW, yTp);
          ctx.stroke();
          ctx.restore();
        }
      }
      if (pos.slPrice != null) {
        const ySl = yOf(pos.slPrice);
        if (ySl >= P.t && ySl <= P.t + plotH) {
          ctx.save();
          ctx.setLineDash([2, 4]);
          ctx.strokeStyle = 'rgba(255, 90, 118, 0.32)';
          ctx.lineWidth = 1;
          ctx.beginPath();
          ctx.moveTo(P.l, ySl);
          ctx.lineTo(P.l + plotW, ySl);
          ctx.stroke();
          ctx.restore();
        }
      }
    }

    // 价格线
    if (line.length >= 2) {
      ctx.beginPath();
      ctx.moveTo(xOf(line[0].t), yOf(line[0].p));
      for (let i = 1; i < line.length; i += 1) ctx.lineTo(xOf(line[i].t), yOf(line[i].p));
      ctx.lineJoin = 'round';
      ctx.lineCap = 'round';
      ctx.lineWidth = 2;
      ctx.strokeStyle = color;
      ctx.shadowColor = `rgba(${rgb}, 0.5)`;
      ctx.shadowBlur = 10;
      ctx.stroke();
      ctx.shadowBlur = 0;
      ctx.shadowColor = 'transparent';
    }

    // 急涨急跌标记
    const alerts = Array.isArray(state?.alerts) ? state.alerts : [];
    let markerCount = 0;
    for (const alert of alerts) {
      if (markerCount >= 60) break;
      if (!(alert.ts >= start && alert.ts <= end)) continue;
      const x = xOf(alert.ts);
      if (x < P.l || x > P.l + plotW) continue;
      const yRaw = yOf(alert.price);
      if (!Number.isFinite(yRaw)) continue;
      const y = clamp(yRaw, P.t + 11, P.t + plotH - 11);
      const up = alert.side === 'UP';
      ctx.beginPath();
      if (up) {
        ctx.moveTo(x, y - 8);
        ctx.lineTo(x - 5, y + 2);
        ctx.lineTo(x + 5, y + 2);
      } else {
        ctx.moveTo(x, y + 8);
        ctx.lineTo(x - 5, y - 2);
        ctx.lineTo(x + 5, y - 2);
      }
      ctx.closePath();
      ctx.fillStyle = up ? 'rgba(34, 211, 154, 0.95)' : 'rgba(255, 90, 118, 0.95)';
      ctx.fill();
      ctx.lineWidth = 1;
      ctx.strokeStyle = 'rgba(6, 11, 20, 0.85)';
      ctx.stroke();
      markerCount += 1;
    }

    // 悬停十字线
    if (hoverMouse && hoverMouse.x >= P.l && hoverMouse.x <= P.l + plotW && hoverMouse.y >= P.t && hoverMouse.y <= P.t + plotH) {
      let nearest = vis[0];
      let bestDist = Infinity;
      for (const point of vis) {
        const d = Math.abs(xOf(point.t) - hoverMouse.x);
        if (d < bestDist) {
          bestDist = d;
          nearest = point;
        }
      }
      const hx = xOf(nearest.t);
      const hy = yOf(nearest.p);
      ctx.save();
      ctx.setLineDash([3, 4]);
      ctx.strokeStyle = 'rgba(190, 208, 230, 0.28)';
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(hx, P.t);
      ctx.lineTo(hx, P.t + plotH);
      ctx.moveTo(P.l, hy);
      ctx.lineTo(P.l + plotW, hy);
      ctx.stroke();
      ctx.restore();
      ctx.beginPath();
      ctx.arc(hx, hy, 4, 0, Math.PI * 2);
      ctx.fillStyle = '#f4f8ff';
      ctx.fill();
      ctx.lineWidth = 2;
      ctx.strokeStyle = color;
      ctx.stroke();
    }

    // 当前价虚线
    const yLast = yOf(last.p);
    ctx.save();
    ctx.setLineDash([3, 5]);
    ctx.strokeStyle = `rgba(${rgb}, 0.38)`;
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(P.l, yLast);
    ctx.lineTo(P.l + plotW, yLast);
    ctx.stroke();
    ctx.restore();

    ctx.restore(); // 结束裁剪

    // 最新价光点
    const lastX = xOf(last.t);
    const lastY = yOf(last.p);
    ctx.beginPath();
    ctx.arc(lastX, lastY, 8, 0, Math.PI * 2);
    ctx.fillStyle = `rgba(${rgb}, 0.16)`;
    ctx.fill();
    ctx.beginPath();
    ctx.arc(lastX, lastY, 4, 0, Math.PI * 2);
    ctx.fillStyle = '#f5f9ff';
    ctx.fill();
    ctx.lineWidth = 2;
    ctx.strokeStyle = color;
    ctx.stroke();

    // 右侧最新价胶囊
    const label = fmtPrice(last.p);
    ctx.font = `600 10px ${MONO_FONT}`;
    const tw = ctx.measureText(label).width;
    const pillW = Math.min(P.r - 6, tw + 12);
    const pillH = 18;
    const px = P.l + plotW + 3;
    const py = clamp(lastY - pillH / 2, 2, h - pillH - 2);
    roundRectPath(ctx, px, py, pillW, pillH, 5);
    ctx.fillStyle = color;
    ctx.fill();
    ctx.fillStyle = '#04120d';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.fillText(label, px + pillW / 2, py + pillH / 2 + 0.5);

    // 悬停提示的开销很低，这里直接根据最新布局更新
    if (hoverMouse) updateChartTooltip();
  }

  function updateChartTooltip() {
    const tip = $('chartTip');
    if (!tip) return;
    if (!chartLayout || !hoverMouse || !chartLayout.vis.length) {
      tip.hidden = true;
      return;
    }
    const { P, plotW, plotH, start, rangeMs, vis } = chartLayout;
    if (
      hoverMouse.x < P.l ||
      hoverMouse.x > P.l + plotW ||
      hoverMouse.y < P.t ||
      hoverMouse.y > P.t + plotH
    ) {
      tip.hidden = true;
      return;
    }
    const xOf = (t) => P.l + ((t - start) / rangeMs) * plotW;
    let nearest = vis[0];
    let bestDist = Infinity;
    for (const point of vis) {
      const d = Math.abs(xOf(point.t) - hoverMouse.x);
      if (d < bestDist) {
        bestDist = d;
        nearest = point;
      }
    }
    const first = vis[0];
    const change = first && first.p ? ((nearest.p - first.p) / first.p) * 100 : null;
    tip.innerHTML = `
      <div class="tip-price">${fmtPrice(nearest.p)}</div>
      <div class="tip-row"><span>${esc(fmtTime(nearest.t))}</span><b>${change == null ? '--' : fmtPct(change, 2)}</b></div>`;
    tip.hidden = false;
    const wrap = $('chartWrap');
    const wrapW = wrap ? wrap.clientWidth : 600;
    const wrapH = wrap ? wrap.clientHeight : 356;
    const tw = tip.offsetWidth || 130;
    const th = tip.offsetHeight || 54;
    let left = hoverMouse.x + 14;
    if (left + tw > wrapW - 6) left = hoverMouse.x - tw - 14;
    if (left < 6) left = 6;
    let top = hoverMouse.y - th - 12;
    if (top < 6) top = hoverMouse.y + 14;
    if (top + th > wrapH - 6) top = wrapH - th - 6;
    tip.style.left = `${left}px`;
    tip.style.top = `${top}px`;
  }

  function drawEquityChart() {
    const canvas = $('equityChart');
    const size = resizeCanvas(canvas);
    if (!size) return;
    const { ctx, w, h } = size;
    ctx.clearRect(0, 0, w, h);
    if (!state) return;
    const acc = liveAccount();
    const curve = Array.isArray(state.equityCurve) ? state.equityCurve : [];
    const points = curve.slice(-120).map((p) => ({ t: p.t, v: p.v }));
    if (acc && Number.isFinite(acc.equity)) {
      if (!points.length) points.push({ t: Date.now(), v: acc.equity });
      else if (Math.abs(points[points.length - 1].v - acc.equity) > 0.0001 || curve.length < 2) {
        points.push({ t: Date.now(), v: acc.equity });
      }
    }
    if (points.length < 2) {
      // 只有一个点也画一条基准线，避免空白的突兀感
      ctx.strokeStyle = 'rgba(148, 163, 184, 0.18)';
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(4, h - 10.5);
      ctx.lineTo(w - 4, h - 10.5);
      ctx.stroke();
      return;
    }

    const values = points.map((p) => p.v);
    let min = Math.min(...values);
    let max = Math.max(...values);
    if (min === max) {
      const pad = Math.max(Math.abs(min) * 0.005, 1);
      min -= pad;
      max += pad;
    } else {
      const pad = (max - min) * 0.1;
      min -= pad;
      max += pad;
    }
    const xOf = (i) => 3 + (i / (points.length - 1)) * (w - 6);
    const yOf = (v) => 5 + ((max - v) / (max - min)) * (h - 10);
    const positive = acc ? acc.equity >= acc.initialBalance : values[values.length - 1] >= values[0];
    const color = positive ? '#22d39a' : '#ff5a76';
    const rgb = positive ? '34,211,154' : '255,90,118';

    const grad = ctx.createLinearGradient(0, 0, 0, h);
    grad.addColorStop(0, `rgba(${rgb}, 0.2)`);
    grad.addColorStop(1, `rgba(${rgb}, 0)`);
    ctx.beginPath();
    ctx.moveTo(xOf(0), yOf(points[0].v));
    for (let i = 1; i < points.length; i += 1) ctx.lineTo(xOf(i), yOf(points[i].v));
    ctx.lineTo(xOf(points.length - 1), h);
    ctx.lineTo(xOf(0), h);
    ctx.closePath();
    ctx.fillStyle = grad;
    ctx.fill();

    ctx.beginPath();
    ctx.moveTo(xOf(0), yOf(points[0].v));
    for (let i = 1; i < points.length; i += 1) ctx.lineTo(xOf(i), yOf(points[i].v));
    ctx.strokeStyle = color;
    ctx.lineWidth = 1.6;
    ctx.lineJoin = 'round';
    ctx.lineCap = 'round';
    ctx.stroke();

    const lx = xOf(points.length - 1);
    const ly = yOf(points[points.length - 1].v);
    ctx.beginPath();
    ctx.arc(lx, ly, 2.6, 0, Math.PI * 2);
    ctx.fillStyle = '#f4f9ff';
    ctx.fill();
    ctx.lineWidth = 1.5;
    ctx.strokeStyle = color;
    ctx.stroke();
  }

  function scheduleCharts() {
    if (chartRaf) return;
    chartRaf = requestAnimationFrame(() => {
      chartRaf = 0;
      drawPriceChart();
      drawEquityChart();
    });
  }

  function clearHover() {
    hoverMouse = null;
    const tip = $('chartTip');
    if (tip) tip.hidden = true;
    scheduleCharts();
  }

  // ====================================================================== 状态应用 / 实时数据

  function applyState(data, { snapshot = false } = {}) {
    if (!data || typeof data !== 'object') return;
    const prev = state;
    const prevSource = prev?.feed?.sourceId || null;
    const newSource = data.feed?.sourceId || null;
    const sourceChanged = prevSource !== newSource;
    const incomingLastTime = Number.isFinite(data.lastTime) ? data.lastTime : 0;
    const incomingPrice = Number.isFinite(data.lastPrice) ? data.lastPrice : null;

    // 保留那些比权威快照更新的本地“尾部”点，避免 SSE 顺序导致图表倒退。
    const tail = [];
    if (!snapshot && !sourceChanged) {
      for (const point of pricePoints) {
        if (point.t > incomingLastTime) tail.push(point);
      }
    }

    if (sourceChanged) {
      liveMetrics = null;
      liveTickT = incomingLastTime;
      lastAppliedTickT = incomingLastTime;
    } else if (snapshot) {
      liveTickT = incomingLastTime;
      lastAppliedTickT = incomingLastTime;
    } else {
      lastAppliedTickT = Math.max(lastAppliedTickT, incomingLastTime);
    }

    if (incomingPrice != null) {
      if (prev?.lastPrice == null || livePrice == null || sourceChanged || snapshot || incomingLastTime >= liveTickT) {
        livePrice = incomingPrice;
        if (incomingLastTime > liveTickT || snapshot || sourceChanged) liveTickT = incomingLastTime;
      }
    }

    state = data;

    // 图表：服务端快照 + 本地更新的尾部
    const history = Array.isArray(data.priceHistory) ? data.priceHistory : [];
    pricePoints = [];
    for (const point of history) {
      if (point && Number.isFinite(point.t) && Number.isFinite(point.p)) pricePoints.push({ t: point.t, p: point.p });
    }
    if (!snapshot) {
      for (const point of tail) appendPricePoint(point.t, point.p);
    }

    // 信号去重集合随快照补齐，防止重连后把旧信号再播报一次
    if (Array.isArray(data.alerts)) {
      for (const alert of data.alerts) {
        if (alert && alert.id) seenAlerts.add(alert.id);
      }
    }

    if (!formInitialized) {
      initializeForm(data.settings || {});
    } else if (!formDirty) {
      syncFormFromSettings(data.settings || {});
    }

    renderAll();
  }

  function onTick(tick) {
    if (!tick || !Number.isFinite(tick.t) || !Number.isFinite(tick.price)) return;
    if (tick.t < lastAppliedTickT) return;
    lastAppliedTickT = tick.t;
    const previousPrice = livePrice;
    livePrice = tick.price;
    liveTickT = tick.t;
    liveMetrics = tick;
    if (previousPrice != null && tick.price !== previousPrice) {
      const dir = tick.price > previousPrice ? 'up' : 'down';
      for (const id of ['topPrice', 'metricPrice']) {
        const el = $(id);
        if (!el) continue;
        el.classList.remove('flash-up', 'flash-down');
        void el.offsetWidth;
        el.classList.add(dir === 'up' ? 'flash-up' : 'flash-down');
        setTimeout(() => el.classList.remove('flash-up', 'flash-down'), 680);
      }
    }
    if (!pricePoints.length || tick.t > pricePoints[pricePoints.length - 1].t) {
      appendPricePoint(tick.t, tick.price);
    } else if (pricePoints.length && tick.t === pricePoints[pricePoints.length - 1].t) {
      pricePoints[pricePoints.length - 1].p = tick.price;
    }
    if (!titleLockUntil) refreshTitle();
    updateHeaderPrice(livePrice);
    renderMetrics();
    renderPosition();
    renderAccount();
    renderHero();
    scheduleCharts();
  }

  function onTradeEvent(event) {
    if (!event || !event.type) return;
    if (event.type === 'open' && event.position) {
      const pos = event.position;
      const auto = pos.trigger === 'alert';
      const action = auto ? (pos.side === 'LONG' ? '追高做多' : '追空做空') : pos.side === 'LONG' ? '手动开多' : '手动开空';
      showToast(
        `已${action} ${fmtQty(pos.qty)} BTC @ ${fmtPrice(pos.entryPrice)} · ${pos.leverage}x`,
        pos.side === 'LONG' ? 'up' : 'down',
        3600,
      );
      return;
    }
    if (event.type === 'close' && event.trade) {
      const t = event.trade;
      const reason = REASON_LABELS[t.exitReason] || t.exitReason || '平仓';
      const pnl = Number(t.netPnl) || 0;
      showToast(
        `${reason}：${t.side === 'LONG' ? '多单' : '空单'} ${fmtSigned(pnl, 2)} USDT（${fmtPct(t.roiPct, 2)}）`,
        pnl > 0 ? 'up' : pnl < 0 ? 'down' : 'info',
        4200,
      );
    }
  }

  function onAlertEvent(alert) {
    if (!alert || !alert.id) return;
    if (seenAlerts.has(alert.id)) return;
    seenAlerts.add(alert.id);
    presentAlert(alert, { preview: false });
  }

  // ====================================================================== SSE

  let eventSource = null;

  function connectStream() {
    if (eventSource) {
      try {
        eventSource.close();
      } catch {
        /* ignore */
      }
    }
    eventSource = new EventSource('/api/stream');
    eventSource.addEventListener('open', () => {
      $('disconnectBanner').hidden = true;
    });
    eventSource.addEventListener('snapshot', (event) => {
      $('disconnectBanner').hidden = true;
      try {
        applyState(JSON.parse(event.data), { snapshot: true });
      } catch (err) {
        console.error('[app] snapshot 解析失败', err);
      }
    });
    eventSource.addEventListener('state', (event) => {
      try {
        applyState(JSON.parse(event.data), { snapshot: false });
      } catch (err) {
        console.error('[app] state 解析失败', err);
      }
    });
    eventSource.addEventListener('tick', (event) => {
      try {
        onTick(JSON.parse(event.data));
      } catch (err) {
        console.error('[app] tick 解析失败', err);
      }
    });
    eventSource.addEventListener('alert', (event) => {
      try {
        onAlertEvent(JSON.parse(event.data));
      } catch (err) {
        console.error('[app] alert 解析失败', err);
      }
    });
    eventSource.addEventListener('trade', (event) => {
      try {
        onTradeEvent(JSON.parse(event.data));
      } catch (err) {
        console.error('[app] trade 解析失败', err);
      }
    });
    eventSource.onerror = () => {
      const banner = $('disconnectBanner');
      if (banner) banner.hidden = false;
    };
  }

  // ====================================================================== 初始 UI / 事件绑定

  function bootUI() {
    // 防止在首个快照到达前修改参数
    const form = $('settingsForm');
    if (form) {
      for (const el of form.querySelectorAll('input')) el.disabled = true;
    }
    for (const id of ['saveSettingsBtn', 'defaultsBtn', 'manualLongBtn', 'manualShortBtn']) {
      const el = $(id);
      if (el) el.disabled = true;
    }
    const pos = $('positionBody');
    if (pos) {
      pos.innerHTML = `
        <div class="pos-empty">
          <div class="radar" aria-hidden="true"><span></span><i></i></div>
          <div class="pos-empty-text">
            <div class="pos-empty-title">正在连接行情与账户</div>
            <div class="pos-empty-sub">首个快照到达后会显示当前持仓、账户权益与历史成交。</div>
          </div>
        </div>`;
    }
    const alerts = $('alertList');
    if (alerts) alerts.innerHTML = emptyRadarHtml('正在扫描明显异动…');
    updateVoiceButton();
    loadSpeechVoices();
    if ('speechSynthesis' in window) {
      try {
        window.speechSynthesis.addEventListener('voiceschanged', loadSpeechVoices);
      } catch {
        /* ignore */
      }
    }
    refreshTitle();
  }

  function bindEvents() {
    // 任何一次页面交互都尝试解锁音频（语音/试听按钮自己处理，不在此重复）
    document.addEventListener(
      'pointerdown',
      (event) => {
        const target = event.target;
        if (target && typeof target.closest === 'function' && target.closest('#voiceBtn, #testVoiceBtn')) return;
        if (!audioUnlocked) unlockAudio().catch(() => {});
      },
      true,
    );

    const voiceBtn = $('voiceBtn');
    if (voiceBtn) {
      voiceBtn.addEventListener('click', async () => {
        if (!audioUnlocked) {
          voiceEnabled = true;
          saveVoicePref();
          await unlockAudio();
          updateVoiceButton();
          if (voiceEnabled) speak('语音盯盘已开启。');
          return;
        }
        if (voiceEnabled) {
          voiceEnabled = false;
          saveVoicePref();
          stopSpeech();
          updateVoiceButton();
          showToast('语音与警报音已关闭', 'info', 2400);
        } else {
          voiceEnabled = true;
          saveVoicePref();
          await unlockAudio();
          updateVoiceButton();
          speak('语音播报已开启。');
        }
      });
    }

    const testVoiceBtn = $('testVoiceBtn');
    if (testVoiceBtn) {
      testVoiceBtn.addEventListener('click', async () => {
        if (!audioUnlocked) {
          voiceEnabled = true;
          saveVoicePref();
          await unlockAudio();
        } else if (!voiceEnabled) {
          voiceEnabled = true;
          saveVoicePref();
          await unlockAudio();
        }
        updateVoiceButton();
        previewAlert();
      });
    }

    const form = $('settingsForm');
    if (form) {
      form.addEventListener('input', (event) => {
        if (event.target && event.target.classList) event.target.classList.remove('invalid');
        formDirty = computeFormDirty();
        updateDirtyFlag();
      });
      form.addEventListener('submit', saveSettings);
    }

    const defaultsBtn = $('defaultsBtn');
    if (defaultsBtn) defaultsBtn.addEventListener('click', restoreDefaults);

    const manualLong = $('manualLongBtn');
    if (manualLong) manualLong.addEventListener('click', () => manualOpen('LONG'));
    const manualShort = $('manualShortBtn');
    if (manualShort) manualShort.addEventListener('click', () => manualOpen('SHORT'));

    const positionBody = $('positionBody');
    if (positionBody) {
      positionBody.addEventListener('click', (event) => {
        const target = event.target;
        if (target && typeof target.closest === 'function' && target.closest('#closePositionBtn')) {
          closePosition();
        }
      });
    }

    const resetBtn = $('resetBtn');
    if (resetBtn) resetBtn.addEventListener('click', openResetDialog);
    const resetCancelBtn = $('resetCancelBtn');
    if (resetCancelBtn) resetCancelBtn.addEventListener('click', closeResetDialog);
    const resetConfirmBtn = $('resetConfirmBtn');
    if (resetConfirmBtn) resetConfirmBtn.addEventListener('click', confirmReset);
    const resetBalance = $('resetBalance');
    if (resetBalance) {
      resetBalance.addEventListener('input', () => resetBalance.classList.remove('invalid'));
    }

    const tabs = $('rangeTabs');
    if (tabs) {
      tabs.addEventListener('click', (event) => {
        const target = event.target;
        const btn = target && typeof target.closest === 'function' ? target.closest('button[data-range]') : null;
        if (!btn) return;
        const nextRange = Number(btn.dataset.range);
        if (![60, 180, 300].includes(nextRange)) return;
        chartRangeSec = nextRange;
        for (const child of tabs.querySelectorAll('button[data-range]')) {
          child.classList.toggle('active', Number(child.dataset.range) === chartRangeSec);
        }
        renderLegends();
        clearHover();
      });
    }

    const priceChart = $('priceChart');
    if (priceChart) {
      priceChart.addEventListener('pointermove', (event) => {
        if (!chartLayout) return;
        const rect = priceChart.getBoundingClientRect();
        hoverMouse = { x: event.clientX - rect.left, y: event.clientY - rect.top };
        updateChartTooltip();
        scheduleCharts();
      });
      priceChart.addEventListener('pointerleave', clearHover);
    }

    window.addEventListener('resize', scheduleCharts);
    if (typeof ResizeObserver !== 'undefined') {
      const wrap = $('chartWrap');
      const eqWrap = document.querySelector('.equity-chart-wrap');
      const ro = new ResizeObserver(() => scheduleCharts());
      if (wrap) ro.observe(wrap);
      if (eqWrap) ro.observe(eqWrap);
    }
  }

  function init() {
    bootUI();
    bindEvents();
    connectStream();
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init, { once: true });
  } else {
    init();
  }
})();
