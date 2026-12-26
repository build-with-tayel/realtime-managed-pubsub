import type { Order } from './orders';

export type OrderAccess = {
  url: string;
  group: string;
  maxLifetimeSeconds: number;
};

export type OrderStatusChangedMessage = {
  type: 'OrderStatusChanged';
  order: Order;
};
