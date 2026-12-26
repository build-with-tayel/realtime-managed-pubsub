import { useEffect, useState } from 'react';
import { followOrderPubSub, type ConnectionState } from '../services/orderPubSub';
import type { Order } from '../types/orders';

export function useOrderPubSub(
  orderId: string,
  delivered: boolean,
  onOrderUpdated: (order: Order) => void,
) {
  const [connection, setConnection] = useState<ConnectionState>('connecting');
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (delivered) return;

    const controller = new AbortController();
    void followOrderPubSub(orderId, controller.signal, {
      onOrder: onOrderUpdated,
      onConnectionState: setConnection,
      onError: setError,
    });

    return () => controller.abort();
  }, [orderId, delivered, onOrderUpdated]);

  return {
    connection: delivered ? ('completed' as const) : connection,
    error: delivered ? null : error,
  };
}
