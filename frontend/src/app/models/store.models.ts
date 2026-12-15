export interface User {
  id: number;
  name: string;
  email: string;
  tier: string;
}

export interface Product {
  id: number;
  sku: string;
  name: string;
  category: string;
  description: string;
  price: number;
  stock: number;
  badge: string;
}

export interface Order {
  id: number;
  userId: number;
  customerName: string;
  customerEmail: string;
  productId: number;
  productName: string;
  quantity: number;
  unitPrice: number;
  totalAmount: number;
  status: 'Pending' | 'Confirmed' | 'Cancelled';
  failureReason?: string | null;
  correlationId: string;
  createdAtUtc: string;
}

export interface OutboxMessage {
  id: string;
  eventType: string;
  payload: string;
  correlationId: string;
  createdAtUtc: string;
  processedAtUtc?: string | null;
}

export interface NotificationLog {
  id: number;
  orderId: number;
  customerEmail: string;
  eventType: string;
  subject: string;
  message: string;
  correlationId: string;
  sentAtUtc: string;
}

export interface CartItem {
  product: Product;
  quantity: number;
}

export interface TraceEntry {
  id: string;
  timestamp: string;
  method: string;
  path: string;
  status: number;
  durationMs: number;
  correlationId: string;
  idempotencyKey?: string;
  idempotentReplay: boolean;
  summary: string;
}

export type ChaosMode = 'normal' | 'slow' | 'fail' | 'flaky';
