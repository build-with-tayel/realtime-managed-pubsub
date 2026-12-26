import { config } from '../config';
import { orderStatuses, type Order } from '../types/orders';
import type { OrderAccess } from '../types/pubSub';

export class OrderApiError extends Error {}

const requestTimeoutMs = 10000;

async function request(path: string, method: 'GET' | 'POST', signal?: AbortSignal): Promise<unknown> {
  const controller = new AbortController();
  const cancel = () => controller.abort();
  const timer = setTimeout(cancel, requestTimeoutMs);
  signal?.addEventListener('abort', cancel, { once: true });
  if (signal?.aborted) cancel();

  try {
    const response = await fetch(`${config.apiBaseUrl}${path}`, {
      method,
      signal: controller.signal,
    });

    if (!response.ok) {
      if (path.endsWith('/negotiate') && response.status === 503) {
        throw new OrderApiError('Managed Web PubSub is unavailable. The backend needs a configured Azure resource.');
      }
      throw new OrderApiError(`Order API request failed (${response.status}).`);
    }

    return await response.json();
  } catch (error) {
    if (error instanceof OrderApiError) throw error;
    if (controller.signal.aborted) throw new OrderApiError('Order API request cancelled or timed out.');
    throw new OrderApiError('Could not reach the order API.');
  } finally {
    clearTimeout(timer);
    signal?.removeEventListener('abort', cancel);
  }
}

export function isOrder(value: unknown): value is Order {
  if (!value || typeof value !== 'object') return false;
  const order = value as Partial<Order>;
  return typeof order.id === 'string' &&
    typeof order.status === 'string' && orderStatuses.includes(order.status) &&
    typeof order.version === 'number' && Number.isSafeInteger(order.version) && order.version >= 0 &&
    typeof order.updatedAt === 'string';
}

export async function createOrder(): Promise<Order> {
  const order = await request('/orders', 'POST');
  if (!isOrder(order)) throw new OrderApiError('The API returned an invalid order.');
  return order;
}

export async function getOrder(orderId: string, signal: AbortSignal): Promise<Order> {
  const order = await request(`/orders/${encodeURIComponent(orderId)}`, 'GET', signal);
  if (!isOrder(order) || order.id !== orderId) {
    throw new OrderApiError('The API returned an invalid order snapshot.');
  }
  return order;
}

export async function negotiateOrder(orderId: string, signal: AbortSignal): Promise<OrderAccess> {
  const response = await request(`/orders/${encodeURIComponent(orderId)}/negotiate`, 'POST', signal);
  const access = response as Partial<OrderAccess> | null;
  if (
    !access || typeof access.url !== 'string' ||
    access.group !== `order:${orderId}` ||
    typeof access.maxLifetimeSeconds !== 'number' ||
    !Number.isFinite(access.maxLifetimeSeconds) || access.maxLifetimeSeconds <= 0 ||
    access.maxLifetimeSeconds > 300
  ) {
    throw new OrderApiError('The API returned invalid Web PubSub access.');
  }

  try {
    const url = new URL(access.url);
    if (url.protocol !== 'wss:' || url.username || url.password || url.hash || !url.searchParams.get('access_token')) {
      throw new Error('Invalid URL');
    }
  } catch {
    // Never include the negotiated URL or token in an error.
    throw new OrderApiError('The API returned invalid Web PubSub access.');
  }

  return access as OrderAccess;
}
