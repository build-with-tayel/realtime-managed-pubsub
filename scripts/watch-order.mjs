const baseUrl = (process.env.API_BASE_URL ?? 'http://localhost:5066').replace(/\/+$/, '');
const orderId = process.argv[2];

if (!/^ORD-\d{4,}$/.test(orderId ?? '')) {
  console.error('Usage: node scripts/watch-order.mjs ORD-0001');
  process.exit(1);
}

async function request(path, method = 'GET') {
  const response = await fetch(baseUrl + path, { method, signal: AbortSignal.timeout(5000) });
  if (!response.ok) {
    throw new Error(`API returned HTTP ${response.status} for ${method} ${path}`);
  }
  return response.json();
}

let socket;
let deadline;
let lastVersion = -1;

function finish(exitCode) {
  clearTimeout(deadline);
  if (socket && socket.readyState < WebSocket.CLOSING) socket.close();
  process.exitCode = exitCode;
}

function apply(order) {
  if (order?.id !== orderId || !Number.isSafeInteger(order.version) || order.version <= lastVersion) return;
  if (!['Placed', 'Preparing', 'OnTheWay', 'Delivered'].includes(order.status)) return;
  lastVersion = order.version;
  console.log(`${order.id}: ${order.status} (version ${order.version})`);
  if (order.status === 'Delivered') finish(0);
}

try {
  const access = await request(`/orders/${orderId}/negotiate`, 'POST');
  if (new URL(access.url).protocol !== 'wss:' || access.group !== `order:${orderId}`) {
    throw new Error('Unexpected access response');
  }

  // The service has already assigned the group in the access token.
  socket = new WebSocket(access.url);
  deadline = setTimeout(() => {
    console.error('Watch timed out after two minutes.');
    finish(1);
  }, 120_000);

  socket.addEventListener('message', (event) => {
    try {
      const message = JSON.parse(event.data);
      if (message.type === 'OrderStatusChanged') apply(message.order);
    } catch {
      console.error('Unexpected message format.');
    }
  });

  socket.addEventListener('open', async () => {
    console.log(`Connected to ${access.group}`);
    try {
      apply(await request(`/orders/${orderId}`));
    } catch {
      console.error('Could not retrieve the current order.');
      finish(1);
    }
  });

  socket.addEventListener('error', () => {
    // A WebSocket error can include the client access URL. Report only a fixed message.
    console.error('Managed Web PubSub connection failed.');
    finish(1);
  });

  socket.addEventListener('close', () => {
    clearTimeout(deadline);
    if (process.exitCode === undefined && lastVersion < 3) {
      console.error('Connection closed before delivery. Run the watcher again to negotiate fresh access.');
      process.exitCode = 1;
    }
  });

  process.once('SIGINT', () => finish(0));
} catch {
  console.error('Could not negotiate managed Web PubSub access. Check the API, order ID and Azure configuration.');
  finish(1);
}
