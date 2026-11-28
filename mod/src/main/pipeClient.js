'use strict';
const { PIPE_PATH, NOT_CONNECTED, COMMANDS, ERROR_CODES, makeRequest, parseMessage } = require('../shared/protocol.js');
const { createLineSplitter } = require('./ndjson.js');

const log = (...a) => { try { console.error('[tunnel]', ...a); } catch { /* ignore */ } };
const codeError = (code, message) => Object.assign(new Error(message), { code });

/**
 * Named-pipe client for the Tunnel service: newline-delimited JSON, hello on every connect,
 * replies matched by id, events pushed to onEvent, reconnect with backoff.
 */
function createPipeClient({
  net, pipePath = PIPE_PATH, hello, onEvent, onState,
  setTimeout: setT = setTimeout, clearTimeout: clearT = clearTimeout,
  backoffMs = [500, 1000, 2000, 4000, 8000, 16000, 30000], requestTimeoutMs = 30000,
}) {
  let state = 'disconnected';
  let socket = null;
  let running = false;
  let attempt = 0;
  let retryTimer = null;
  let nextId = 1;
  const pending = new Map(); // id -> { resolve, reject, timer }

  function setState(s) {
    if (state === s) return;
    state = s;
    try { onState(s); } catch (e) { log('onState failed', e); }
  }

  function failPending() {
    for (const [id, p] of pending) {
      pending.delete(id);
      clearT(p.timer);
      p.reject(codeError(NOT_CONNECTED, 'Not connected to the Tunnel service'));
    }
  }

  function scheduleReconnect() {
    if (!running || retryTimer) return;
    const delay = backoffMs[Math.min(attempt, backoffMs.length - 1)];
    attempt++;
    retryTimer = setT(() => { retryTimer = null; connect(); }, delay);
  }

  function handleLine(line) {
    if (!line.trim()) return;
    let m;
    try { m = parseMessage(line); } catch (e) { log('bad message from service', e.message); return; }
    // The service is really talking to us: only now start the backoff over. Resetting it on the bare connect would
    // turn "the service drops this client right after connecting" (not a registered Discord) into a 2-per-second
    // reconnect loop that also fills the service log.
    attempt = 0;
    if (m.kind === 'reply') {
      const p = pending.get(m.id);
      if (!p) return;
      pending.delete(m.id);
      clearT(p.timer);
      if (m.ok) p.resolve(m.result);
      else {
        const err = m.error && typeof m.error === 'object' ? m.error : {};
        p.reject(codeError(typeof err.code === 'string' ? err.code : ERROR_CODES.internal,
          typeof err.message === 'string' ? err.message : 'Service error'));
      }
    } else {
      try { onEvent({ event: m.event, data: m.data }); } catch (e) { log('onEvent failed', e); }
    }
  }

  function connect() {
    if (!running) return;
    setState('connecting');
    let sock;
    try {
      sock = net.connect(pipePath);
    } catch (e) {
      log('connect failed', e);
      setState('disconnected');
      scheduleReconnect();
      return;
    }
    socket = sock;
    const splitter = createLineSplitter(line => { try { handleLine(line); } catch (e) { log('line handler failed', e); } });
    let closed = false;
    const onClosed = () => {
      if (closed) return;
      closed = true;
      if (socket === sock) socket = null;
      failPending();
      setState('disconnected');
      scheduleReconnect();
    };
    sock.on('connect', () => {
      try {
        if (socket !== sock) return;
        let args;
        try { args = hello(); } catch (e) { log('hello() failed', e); args = {}; }
        const id = nextId++;
        // The hello reply is not awaited by anyone; register it so the reply is consumed quietly.
        pending.set(id, {
          resolve() {},
          reject(e) { if (e.code !== NOT_CONNECTED) log('hello refused', e.code, e.message); },
          timer: null,
        });
        sock.write(makeRequest(id, COMMANDS.hello, args) + '\n');
        setState('connected');
      } catch (e) {
        log('hello failed', e);
        sock.destroy();
      }
    });
    sock.on('data', chunk => {
      try { splitter.push(chunk); } catch (e) { log('dropping connection:', e.message); sock.destroy(); }
    });
    sock.on('error', e => { log('pipe error', e.code || e.message); });
    sock.on('close', onClosed);
  }

  return {
    start() {
      if (running) return;
      running = true;
      attempt = 0;
      try { connect(); } catch (e) { log('start failed', e); }
    },
    stop() {
      running = false;
      if (retryTimer) { clearT(retryTimer); retryTimer = null; }
      const s = socket;
      socket = null;
      if (s) { try { s.destroy(); } catch { /* ignore */ } }
      failPending();
      setState('disconnected');
    },
    request(cmd, args) {
      return new Promise((resolve, reject) => {
        if (state !== 'connected' || !socket) {
          reject(codeError(NOT_CONNECTED, 'Not connected to the Tunnel service'));
          return;
        }
        const id = nextId++;
        let line;
        try { line = makeRequest(id, cmd, args); } catch (e) { reject(codeError(ERROR_CODES.badRequest, e.message)); return; }
        const timer = setT(() => {
          if (pending.delete(id)) reject(codeError(ERROR_CODES.internal, 'The Tunnel service did not answer in time'));
        }, requestTimeoutMs);
        pending.set(id, { resolve, reject, timer });
        try { socket.write(line + '\n'); } catch (e) {
          pending.delete(id); clearT(timer);
          reject(codeError(NOT_CONNECTED, e.message));
        }
      });
    },
    get state() { return state; },
  };
}

module.exports = { createPipeClient };
