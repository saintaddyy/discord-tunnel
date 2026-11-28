'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const net = require('node:net');
const crypto = require('node:crypto');
const { createPipeClient } = require('../../src/main/pipeClient.js');
const { createLineSplitter } = require('../../src/main/ndjson.js');

const newPath = () => `\\\\.\\pipe\\Tunnel-test-${crypto.randomUUID()}`;

// A real named-pipe server. handler(line, socket) may return a reply object (written back as one line).
function fakeServer(handler, pipePath = newPath()) {
  const sockets = new Set();
  const server = net.createServer(sock => {
    sockets.add(sock);
    sock.on('close', () => sockets.delete(sock));
    sock.on('error', () => {});
    let buf = '';
    sock.on('data', d => {
      buf += d.toString('utf8');
      let i;
      while ((i = buf.indexOf('\n')) >= 0) {
        const line = buf.slice(0, i); buf = buf.slice(i + 1);
        const reply = handler(line, sock);
        if (reply) sock.write(JSON.stringify(reply) + '\n');
      }
    });
  });
  return new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(pipePath, () => resolve({
      path: pipePath,
      sockets,
      push(obj) { for (const s of sockets) s.write(JSON.stringify(obj) + '\n'); },
      close() {
        for (const s of sockets) s.destroy();
        return new Promise(r => server.close(() => r()));
      },
    }));
  });
}

async function waitFor(cond, ms = 3000) {
  const end = Date.now() + ms;
  while (!cond()) {
    if (Date.now() > end) throw new Error('waitFor timed out');
    await new Promise(r => setTimeout(r, 5));
  }
}

const okEcho = line => { const m = JSON.parse(line); return { id: m.id, ok: true, result: { echo: m.cmd } }; };

function client(srvPath, extra = {}) {
  return createPipeClient({ net, pipePath: srvPath, hello: () => ({ variant: 'stable' }), onEvent() {}, onState() {}, ...extra });
}

test('sends hello first, then request/reply by id', async (t) => {
  const seen = [];
  const srv = await fakeServer(line => { seen.push(JSON.parse(line)); return okEcho(line); });
  const c = client(srv.path);
  t.after(async () => { c.stop(); await srv.close(); });
  c.start(); await waitFor(() => c.state === 'connected');
  assert.deepEqual(await c.request('getStatus'), { echo: 'getStatus' });
  assert.deepEqual(seen.map(m => m.cmd), ['hello', 'getStatus']);
  assert.deepEqual(seen[0].args, { variant: 'stable' });
});

test('concurrent requests resolve by id even when replies come out of order', async (t) => {
  const pending = [];
  const srv = await fakeServer((line, sock) => {
    const m = JSON.parse(line);
    if (m.cmd === 'hello') return { id: m.id, ok: true };
    pending.push(m);
    if (pending.length === 2) for (const p of pending.reverse()) sock.write(JSON.stringify({ id: p.id, ok: true, result: { cmd: p.cmd } }) + '\n');
    return undefined;
  });
  const c = client(srv.path);
  t.after(async () => { c.stop(); await srv.close(); });
  c.start(); await waitFor(() => c.state === 'connected');
  const [a, b] = await Promise.all([c.request('getStatus'), c.request('checkUpdate')]);
  assert.deepEqual(a, { cmd: 'getStatus' });
  assert.deepEqual(b, { cmd: 'checkUpdate' });
});

test('error reply rejects with code', async (t) => {
  const srv = await fakeServer(line => {
    const m = JSON.parse(line);
    if (m.cmd === 'hello') return { id: m.id, ok: true };
    return { id: m.id, ok: false, error: { code: 'rateLimited', message: 'Too many restarts' } };
  });
  const c = client(srv.path);
  t.after(async () => { c.stop(); await srv.close(); });
  c.start(); await waitFor(() => c.state === 'connected');
  await assert.rejects(c.request('setEnabled', { enabled: true }), err => err.code === 'rateLimited' && err.message === 'Too many restarts');
});

test('events delivered', async (t) => {
  const events = [];
  const srv = await fakeServer(okEcho);
  const c = client(srv.path, { onEvent: m => events.push(m) });
  t.after(async () => { c.stop(); await srv.close(); });
  // The client can be "connected" a moment before the server's own connection callback has run: push needs the socket.
  c.start(); await waitFor(() => c.state === 'connected' && srv.sockets.size === 1);
  srv.push({ event: 'status', data: { state: 'on' } });
  await waitFor(() => events.length === 1);
  assert.deepEqual(events[0], { event: 'status', data: { state: 'on' } });
});

test('throwing onEvent / onState never breaks the client', async (t) => {
  const srv = await fakeServer(okEcho);
  const c = client(srv.path, { onEvent() { throw new Error('boom'); }, onState() { throw new Error('boom'); } });
  t.after(async () => { c.stop(); await srv.close(); });
  c.start(); await waitFor(() => c.state === 'connected' && srv.sockets.size === 1);
  srv.push({ event: 'status', data: {} });
  assert.deepEqual(await c.request('getStatus'), { echo: 'getStatus' });
});

test('server restart → reconnects with backoff', async (t) => {
  const states = [];
  let srv = await fakeServer(okEcho);
  const p = srv.path;
  const c = client(p, { onState: s => states.push(s), backoffMs: [10, 20] });
  t.after(async () => { c.stop(); await srv.close(); });
  c.start(); await waitFor(() => c.state === 'connected');
  await srv.close();
  await waitFor(() => c.state !== 'connected');
  await new Promise(r => setTimeout(r, 60)); // a few failed attempts while the server is gone
  srv = await fakeServer(okEcho, p);
  await waitFor(() => c.state === 'connected');
  assert.ok(states.includes('disconnected'));
  assert.equal(states[states.length - 1], 'connected');
  assert.deepEqual(await c.request('getStatus'), { echo: 'getStatus' });
});

test('a server that drops the client right after connect → backoff keeps growing, no tight reconnect loop', async (t) => {
  let connects = 0;
  const p = newPath();
  const server = net.createServer(sock => { connects++; sock.on('error', () => {}); sock.destroy(); });
  await new Promise((resolve, reject) => { server.once('error', reject); server.listen(p, resolve); });
  const delays = [];
  const c = client(p, { backoffMs: [5, 10, 20, 100000], setTimeout: (fn, ms) => { delays.push(ms); return setTimeout(fn, ms); } });
  t.after(async () => { c.stop(); await new Promise(r => server.close(() => r())); });
  c.start();
  await waitFor(() => delays.includes(100000));
  assert.deepEqual(delays.slice(0, 4), [5, 10, 20, 100000]);
  assert.ok(connects <= 4, 'connects: ' + connects);
});

test('backoff starts over once the service has answered', async (t) => {
  const delays = [];
  let srv = await fakeServer(okEcho);
  const p = srv.path;
  const c = client(p, { backoffMs: [10, 20, 40], setTimeout: (fn, ms) => { if (ms < 1000) delays.push(ms); return setTimeout(fn, ms); } });
  t.after(async () => { c.stop(); await srv.close(); });
  c.start(); await waitFor(() => c.state === 'connected');
  await c.request('getStatus');
  await srv.close();
  await waitFor(() => delays.length >= 3); // 10, 20, 40 while the server is gone
  srv = await fakeServer(okEcho, p);
  await waitFor(() => c.state === 'connected');
  await c.request('getStatus');
  const before = delays.length;
  await srv.close();
  await waitFor(() => delays.length > before);
  assert.equal(delays[before], 10);
});

test('disconnect rejects pending requests with notConnected', async (t) => {
  const srv = await fakeServer(line => { const m = JSON.parse(line); return m.cmd === 'hello' ? { id: m.id, ok: true } : undefined; });
  const c = client(srv.path, { backoffMs: [1000] });
  t.after(async () => { c.stop(); await srv.close(); });
  c.start(); await waitFor(() => c.state === 'connected');
  const r = c.request('getStatus');
  await waitFor(() => srv.sockets.size === 1);
  for (const s of srv.sockets) s.destroy();
  await assert.rejects(r, err => err.code === 'notConnected');
});

test('request while disconnected rejects notConnected', async () => {
  const c = client(newPath(), { backoffMs: [1000] });
  await assert.rejects(c.request('getStatus'), err => err.code === 'notConnected');
  c.start();
  await assert.rejects(c.request('getStatus'), err => err.code === 'notConnected');
  c.stop();
});

test('request timeout rejects without breaking the connection', async (t) => {
  const srv = await fakeServer(line => { const m = JSON.parse(line); return m.cmd === 'hello' ? { id: m.id, ok: true } : undefined; });
  const c = client(srv.path, { requestTimeoutMs: 30 });
  t.after(async () => { c.stop(); await srv.close(); });
  c.start(); await waitFor(() => c.state === 'connected');
  await assert.rejects(c.request('getStatus'), err => err.code === 'internal' || err.code === 'timeout');
  assert.equal(c.state, 'connected');
});

test('oversized line drops connection, no throw', async (t) => {
  const states = [];
  const srv = await fakeServer(okEcho);
  const c = client(srv.path, { onState: s => states.push(s), backoffMs: [5000] });
  t.after(async () => { c.stop(); await srv.close(); });
  c.start(); await waitFor(() => c.state === 'connected');
  for (const s of srv.sockets) s.write('x'.repeat(70000));
  await waitFor(() => c.state === 'disconnected');
  assert.ok(states.includes('disconnected'));
});

test('stop() ends the connection and does not reconnect', async (t) => {
  const srv = await fakeServer(okEcho);
  const c = client(srv.path, { backoffMs: [5] });
  t.after(() => srv.close());
  c.start(); await waitFor(() => c.state === 'connected');
  c.stop();
  await new Promise(r => setTimeout(r, 50));
  assert.equal(c.state, 'disconnected');
  assert.equal(srv.sockets.size, 0);
});

test('line splitter: split chunks, utf8 across chunk border, oversize throws', () => {
  const lines = [];
  const s = createLineSplitter(l => lines.push(l), 16);
  const buf = Buffer.from('ab\nпр\n', 'utf8');
  s.push(buf.subarray(0, 5)); s.push(buf.subarray(5));
  assert.deepEqual(lines, ['ab', 'пр']);
  s.push(Buffer.from('cd\r\n'));
  assert.deepEqual(lines, ['ab', 'пр', 'cd']);
  assert.throws(() => s.push(Buffer.from('x'.repeat(20))), RangeError);
});
