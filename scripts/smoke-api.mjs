const baseUrl = (process.env.API_BASE_URL ?? 'http://127.0.0.1:5066').replace(/\/+$/, '');
const mode = process.env.PUBSUB_SMOKE_MODE ?? 'local';
const environment = process.env.DEPLOY_ENVIRONMENT;
const retrySeconds = Number(process.env.NEGOTIATION_RETRY_SECONDS ?? '0');
const sockets = [];

class SmokeFailure extends Error {}

function check(condition, message) {
  if (!condition) throw new SmokeFailure(message);
}

const sleep = (milliseconds) => new Promise((resolve) => setTimeout(resolve, milliseconds));

async function request(path, method = 'GET') {
  const response = await fetch(baseUrl + path, { method, signal: AbortSignal.timeout(10000) });
  return { response, body: await response.json() };
}

async function verifyDocumentation() {
  if (!environment) return;
  const expected = environment === 'prod' ? 404 : 200;
  for (const path of ['/swagger/index.html', '/openapi/v1.json']) {
    const response = await fetch(baseUrl + path, { signal: AbortSignal.timeout(10000) });
    check(response.status === expected, `Unexpected documentation status for ${path}`);
    if (expected === 200 && path.endsWith('.json')) {
      const document = await response.json();
      const negotiation = document.paths?.['/orders/{id}/negotiate']?.post;
      const example = negotiation?.responses?.['200']?.content?.['application/json']?.example;
      check(example?.url?.endsWith('access_token=REDACTED'), 'Negotiation documentation is missing its redacted example');
    }
  }
}

async function createOrder() {
  const { response, body } = await request('/orders', 'POST');
  check(response.status === 201 && body.status === 'Placed' && body.version === 0, 'Order creation failed');
  check(typeof body.id === 'string' && /^ORD-\d{4,}$/.test(body.id), 'Invalid order identifier');
  return body;
}

async function advance(order, status, version, outcome) {
  const { response, body } = await request(`/orders/${order.id}/advance`, 'POST');
  check(response.status === 200, 'Order advance failed');
  check(body.id === order.id && body.status === status && body.version === version, 'Unexpected order snapshot');
  check(response.headers.get('x-order-publish-status') === outcome, 'Unexpected publish outcome');
  return body;
}

async function negotiate(order) {
  const retryUntil = Date.now() + retrySeconds * 1000;
  while (true) {
    const { response, body } = await request(`/orders/${order.id}/negotiate`, 'POST');
    check(response.headers.get('cache-control')?.includes('no-store'), 'Negotiation response must use no-store');
    if (response.status === 200) {
      check(body.group === `order:${order.id}`, 'Unexpected negotiated group');
      check(Number.isFinite(body.maxLifetimeSeconds) && body.maxLifetimeSeconds > 0 && body.maxLifetimeSeconds <= 300,
        'Invalid negotiated token lifetime');
      const url = new URL(body.url);
      check(url.protocol === 'wss:' && Boolean(url.searchParams.get('access_token')), 'Invalid client access URL');
      if (process.env.WEB_PUBSUB_ENDPOINT) {
        check(url.host === new URL(process.env.WEB_PUBSUB_ENDPOINT).host, 'Unexpected Web PubSub service');
      }
      if (process.env.WEB_PUBSUB_HUB) {
        check(url.pathname === `/client/hubs/${process.env.WEB_PUBSUB_HUB}`, 'Unexpected Web PubSub hub');
      }
      return body;
    }

    if (response.status !== 503 || Date.now() >= retryUntil) {
      throw new SmokeFailure(`Managed negotiation returned HTTP ${response.status}`);
    }
    await sleep(10000);
  }
}

function closeSocket(socket) {
  try {
    if (socket.readyState < WebSocket.CLOSING) socket.close();
  } catch {
    // Cleanup must not expose the access URL.
  }
}

async function connect(access) {
  const socket = new WebSocket(access.url);
  sockets.push(socket);
  const events = [];
  let failed = false;
  socket.addEventListener('error', () => { failed = true; });

  socket.addEventListener('message', (event) => {
    try {
      const message = JSON.parse(event.data);
      if (message?.type === 'OrderStatusChanged') events.push(message.order);
    } catch {
      // A malformed event is ignored; the expected event check will time out.
    }
  });

  const openDeadline = Date.now() + 15000;
  while (!failed && socket.readyState === WebSocket.CONNECTING && Date.now() < openDeadline) {
    await sleep(25);
  }
  check(!failed && socket.readyState === WebSocket.OPEN, 'Managed WebSocket connection failed or timed out');
  return { socket, events };
}

async function waitForVersion(subscriber, expected) {
  const deadline = Date.now() + 10000;
  while (Date.now() < deadline) {
    const received = subscriber.events.find((order) => order?.id === expected.id && order.version === expected.version);
    if (received) {
      check(received.status === expected.status && received.updatedAt === expected.updatedAt, 'Published order payload did not match HTTP snapshot');
      return;
    }
    check(subscriber.socket.readyState === WebSocket.OPEN, 'Managed WebSocket closed before the expected event');
    await sleep(25);
  }
  throw new SmokeFailure('Timed out waiting for the expected order event');
}

async function localSmoke(first, second) {
  const { response } = await request(`/orders/${first.id}/negotiate`, 'POST');
  check(response.status === 503 && response.headers.get('cache-control')?.includes('no-store'),
    'Offline negotiation did not return HTTP 503/no-store');
  for (const [index, status] of ['Preparing', 'OnTheWay', 'Delivered'].entries()) {
    await advance(first, status, index + 1, 'Logged');
  }
  await advance(first, 'Delivered', 3, 'Unchanged');
  const other = await request(`/orders/${second.id}`);
  check(other.response.status === 200 && other.body.version === 0 && other.body.status === 'Placed',
    'Advancing the first order changed the second order');
  console.log('Offline PubSub smoke passed: order lifecycle, local publishing, group isolation and negotiation fallback.');
}

async function managedSmoke(first, second) {
  const firstSubscriber = await connect(await negotiate(first));
  const secondSubscriber = await connect(await negotiate(second));

  for (const [index, status] of ['Preparing', 'OnTheWay', 'Delivered'].entries()) {
    const order = await advance(first, status, index + 1, 'Published');
    await waitForVersion(firstSubscriber, order);
  }
  await advance(first, 'Delivered', 3, 'Unchanged');

  const secondUpdated = await advance(second, 'Preparing', 1, 'Published');
  await waitForVersion(secondSubscriber, secondUpdated);
  await sleep(300);
  check(firstSubscriber.events.length === 3 && firstSubscriber.events.every((order) => order?.id === first.id),
    'Unexpected event or duplicate in the first order group');
  check(secondSubscriber.events.length === 1 && secondSubscriber.events[0]?.id === second.id,
    'Unexpected event in the second order group');

  const final = await request(`/orders/${first.id}`);
  check(final.response.status === 200 && final.body.status === 'Delivered' && final.body.version === 3,
    'Final stored order did not match delivered event');
  console.log('Managed PubSub smoke passed: scoped negotiation, WebSocket connections, targeted events and terminal state.');
}

let timer;
try {
  check(['local', 'managed'].includes(mode), 'Invalid smoke mode');
  check(!environment || ['dev', 'staging', 'prod'].includes(environment), 'Invalid deployment environment');
  check(Number.isInteger(retrySeconds) && retrySeconds >= 0 && retrySeconds <= 1800, 'Invalid negotiation retry period');
  timer = setTimeout(() => {
    console.error('PubSub smoke exceeded its deadline.');
    for (const socket of sockets) closeSocket(socket);
    process.exit(1);
  }, (90 + retrySeconds) * 1000);

  const health = await request('/health');
  check(health.response.status === 200 && health.body.status === 'Healthy', 'API health check failed');
  await verifyDocumentation();

  const first = await createOrder();
  const second = await createOrder();
  check(first.id !== second.id, 'Order IDs must be distinct');
  const missing = await request('/orders/ORD-MISSING/negotiate', 'POST');
  check(missing.response.status === 404 && missing.response.headers.get('cache-control')?.includes('no-store'),
    'Unknown order negotiation did not return HTTP 404/no-store');

  if (mode === 'managed') await managedSmoke(first, second);
  else await localSmoke(first, second);
} catch (error) {
  console.error(error instanceof SmokeFailure ? error.message : 'PubSub smoke failed during an API or broker operation.');
  process.exitCode = 1;
} finally {
  for (const socket of sockets) closeSocket(socket);
  clearTimeout(timer);
}
