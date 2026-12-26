import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { createServer } from 'node:http';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const appRoot = fileURLToPath(new URL('../', import.meta.url));
const compiled = mkdtempSync(join(tmpdir(), 'pubsub-mobile-'));

const orderId = 'ORD-0001';
const snapshots = ['Placed', 'Preparing', 'OnTheWay', 'Delivered'].map((status, version) => ({
  id: orderId, status, version, updatedAt: `2026-12-25T12:0${version}:00Z`,
}));
let snapshot = snapshots[0];
let negotiations = 0;
let unavailable = false;

// Exercise the real client HTTP code against a controlled negotiation response.
const server = createServer((request, response) => {
  response.setHeader('Content-Type', 'application/json');
  if (request.method === 'POST' && request.url === `/orders/${orderId}/negotiate`) {
    negotiations++;
    if (unavailable) {
      response.writeHead(503).end(JSON.stringify({ title: 'Web PubSub unavailable' }));
    } else {
      response.end(JSON.stringify({
        url: `wss://broker.example/client/hubs/orders?access_token=test-only-${negotiations}`,
        group: `order:${orderId}`,
        maxLifetimeSeconds: 300,
      }));
    }
  } else if (request.method === 'GET' && request.url === `/orders/${orderId}`) {
    response.end(JSON.stringify(snapshot));
  } else {
    response.writeHead(404).end('{}');
  }
});

// A simulated broker allows token refresh and event delivery checks without Azure credentials.
const sockets = [];
class SimulatedWebSocket {
  static CONNECTING = 0;
  static OPEN = 1;
  static CLOSING = 2;
  static CLOSED = 3;

  readyState = SimulatedWebSocket.CONNECTING;

  constructor(url) {
    this.url = url;
    sockets.push(this);
    queueMicrotask(() => {
      if (this.readyState !== SimulatedWebSocket.CONNECTING) return;
      this.readyState = SimulatedWebSocket.OPEN;
      this.onopen?.();
    });
  }

  publish(order) {
    if (this.readyState === SimulatedWebSocket.OPEN) {
      this.onmessage?.({ data: JSON.stringify({ type: 'OrderStatusChanged', order }) });
    }
  }

  close() {
    this.readyState = SimulatedWebSocket.CLOSED;
    this.onclose?.();
  }
}

async function waitFor(predicate, description) {
  const deadline = Date.now() + 12000;
  while (!predicate()) {
    if (Date.now() >= deadline) throw new Error(`Timed out: ${description}`);
    await new Promise((resolve) => setTimeout(resolve, 25));
  }
}

const controller = new AbortController();
const offlineController = new AbortController();
const originalSocket = globalThis.WebSocket;
const originalApiUrl = process.env.EXPO_PUBLIC_API_URL;

try {
  const compilation = spawnSync(process.execPath, [
    require.resolve('typescript/bin/tsc'),
    '--ignoreConfig', '--strict', '--skipLibCheck', '--target', 'ES2022',
    '--module', 'Node16', '--moduleResolution', 'Node16', '--types', 'node',
    '--rootDir', 'src', '--outDir', compiled,
    'src/services/orderPubSub.ts', 'src/services/orderUpdates.ts',
  ], { cwd: appRoot, stdio: 'inherit' });
  assert.equal(compilation.status, 0, 'mobile service compilation');

  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', resolve);
  });
  process.env.EXPO_PUBLIC_API_URL = `http://127.0.0.1:${server.address().port}`;
  globalThis.WebSocket = SimulatedWebSocket;

  const { followOrderPubSub } = require(join(compiled, 'services/orderPubSub.js'));
  const { applyOrderUpdate } = require(join(compiled, 'services/orderUpdates.js'));

  const states = [];
  const errors = [];
  const versions = [];
  let orders = [snapshots[0]];
  const following = followOrderPubSub(orderId, controller.signal, {
    onOrder: (order) => {
      versions.push(order.version);
      orders = applyOrderUpdate(orders, order);
    },
    onConnectionState: (state) => states.push(state),
    onError: (message) => errors.push(message),
  });

  await waitFor(() => states.at(-1) === 'connected', 'initial negotiation and snapshot');
  assert.equal(negotiations, 1);
  sockets[0].publish({ ...snapshots[1], id: 'ORD-0002' });
  sockets[0].publish(snapshots[1]);
  sockets[0].publish(snapshots[0]);
  assert.deepEqual(orders, [snapshots[1]]);

  snapshot = snapshots[2];
  sockets[0].close();
  await waitFor(() => states.at(-1) === 'reconnecting', 'reconnect state');
  await waitFor(() => states.at(-1) === 'connected' && orders[0].version === 2, 'new token and recovery snapshot');
  assert.equal(negotiations, 2);
  assert.notEqual(sockets[0].url, sockets[1].url);

  sockets[1].publish(snapshots[1]);
  sockets[1].publish(snapshots[3]);
  await following;
  assert.deepEqual(versions, [0, 1, 2, 3]);
  assert.deepEqual(orders, [snapshots[3]]);
  assert.equal(sockets[1].readyState, SimulatedWebSocket.CLOSED);
  assert.equal(negotiations, 2);

  unavailable = true;
  const offline = followOrderPubSub(orderId, offlineController.signal, {
    onOrder: () => assert.fail('Offline client should not receive messages'),
    onConnectionState: () => {},
    onError: (message) => errors.push(message),
  });
  await waitFor(() => errors.some((error) => error?.includes('Managed Web PubSub is unavailable')), 'offline state');
  offlineController.abort();
  await offline;
  assert.equal(sockets.length, 2);
  assert.ok(errors.every((error) => !error?.includes('access_token=') && !error?.includes('test-only-')));
  console.log('Mobile PubSub smoke passed: scoped negotiation, progress, stale and unrelated updates, fresh token, reconnect snapshot, delivery cleanup and offline error.');
} finally {
  controller.abort();
  offlineController.abort();
  globalThis.WebSocket = originalSocket;
  if (originalApiUrl === undefined) delete process.env.EXPO_PUBLIC_API_URL;
  else process.env.EXPO_PUBLIC_API_URL = originalApiUrl;
  await new Promise((resolve) => server.close(resolve));
  rmSync(compiled, { recursive: true, force: true });
}
