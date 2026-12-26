import { getOrder, isOrder, negotiateOrder, OrderApiError } from './orders';
import type { Order } from '../types/orders';
import type { OrderStatusChangedMessage } from '../types/pubSub';

export type ConnectionState = 'connecting' | 'connected' | 'reconnecting';

type Handlers = {
  onOrder: (order: Order) => void;
  onConnectionState: (state: ConnectionState) => void;
  onError: (message: string | null) => void;
};

const initialRetryMs = 1000;
const maximumRetryMs = 30000;
const connectionTimeoutMs = 15000;

export async function followOrderPubSub(
  orderId: string,
  signal: AbortSignal,
  handlers: Handlers,
): Promise<void> {
  let retryMs = initialRetryMs;
  let latestVersion = -1;

  function applyOrder(order: Order): boolean {
    if (order.id !== orderId || order.version <= latestVersion) return false;
    latestVersion = order.version;
    handlers.onOrder(order);
    return order.status === 'Delivered';
  }

  while (!signal.aborted) {
    try {
      // Every attempt uses a newly negotiated URL. The service grants initial group membership.
      const access = await negotiateOrder(orderId, signal);
      if (signal.aborted) return;

      const delivered = await connectOnce(access.url, orderId, signal, handlers, applyOrder, () => {
        retryMs = initialRetryMs;
      });
      if (delivered || signal.aborted) return;
    } catch (error) {
      if (!signal.aborted) {
        handlers.onError(error instanceof OrderApiError ? error.message : 'Web PubSub connection failed.');
      }
    }

    if (signal.aborted) return;
    handlers.onConnectionState('reconnecting');
    await waitForRetry(retryMs, signal);
    retryMs = Math.min(maximumRetryMs, retryMs * 2);
  }
}

function connectOnce(
  url: string,
  orderId: string,
  signal: AbortSignal,
  handlers: Handlers,
  applyOrder: (order: Order) => boolean,
  onReady: () => void,
): Promise<boolean> {
  return new Promise((resolve) => {
    const socket = new WebSocket(url);
    const snapshotController = new AbortController();
    let finished = false;
    const abort = () => finish(false);
    const timeout = setTimeout(() => fail('Managed Web PubSub connection timed out.'), connectionTimeoutMs);

    function finish(delivered: boolean) {
      if (finished) return;
      finished = true;
      clearTimeout(timeout);
      snapshotController.abort();
      signal.removeEventListener('abort', abort);
      socket.onopen = null;
      socket.onmessage = null;
      socket.onerror = null;
      socket.onclose = null;

      try {
        if (socket.readyState === WebSocket.CONNECTING || socket.readyState === WebSocket.OPEN) {
          socket.close(1000);
        }
      } catch {
        // Cleanup must complete even if the transport is already closing.
      } finally {
        resolve(delivered);
      }
    }

    function fail(message: string) {
      if (!finished && !signal.aborted) handlers.onError(message);
      finish(false);
    }

    socket.onmessage = ({ data }) => {
      if (finished || signal.aborted) return;

      try {
        const message = JSON.parse(data) as Partial<OrderStatusChangedMessage>;
        if (message?.type !== 'OrderStatusChanged') return;
        if (!isOrder(message.order) || message.order.id !== orderId) return;
        if (applyOrder(message.order)) finish(true);
      } catch {
        fail('Received an invalid Web PubSub event.');
      }
    };

    socket.onopen = async () => {
      if (signal.aborted) {
        finish(false);
        return;
      }

      try {
        // Read after connecting to recover updates missed before or during reconnection.
        // An event received while this request is pending can have a newer version.
        const snapshot = await getOrder(orderId, snapshotController.signal);
        if (finished || signal.aborted) return;
        if (applyOrder(snapshot)) {
          finish(true);
          return;
        }

        clearTimeout(timeout);
        onReady();
        handlers.onError(null);
        handlers.onConnectionState('connected');
      } catch {
        if (!finished) fail('Could not recover the latest order snapshot.');
      }
    };

    socket.onerror = () => fail('Managed Web PubSub connection failed.');
    socket.onclose = () => fail('Managed Web PubSub connection closed; reconnecting.');
    signal.addEventListener('abort', abort, { once: true });
    if (signal.aborted) abort();
  });
}

function waitForRetry(milliseconds: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    const finish = () => {
      clearTimeout(timer);
      signal.removeEventListener('abort', finish);
      resolve();
    };
    const timer = setTimeout(finish, milliseconds);
    signal.addEventListener('abort', finish, { once: true });
    if (signal.aborted) finish();
  });
}
