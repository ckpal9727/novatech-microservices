import { Injectable, inject, signal } from '@angular/core';
import { HttpClient, HttpErrorResponse, HttpHeaders, HttpResponse } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../environments/environment';
import {
  ChaosMode,
  NotificationLog,
  Order,
  OutboxMessage,
  Product,
  TraceEntry,
  User
} from '../models/store.models';

export interface PlaceOrderResult {
  ok: boolean;
  status: number;
  order?: Order;
  error?: string;
  correlationId: string;
  idempotencyKey: string;
  idempotentReplay: boolean;
  durationMs: number;
}

@Injectable({ providedIn: 'root' })
export class StoreApiService {
  private readonly http = inject(HttpClient);
  private readonly gatewayUrl = environment.gatewayUrl;
  private jwtToken: string | null = null;

  readonly traces = signal<TraceEntry[]>([]);

  async authenticateUser(user: User): Promise<void> {
    const res = await firstValueFrom(
      this.http.post<{ token: string }>(`${this.gatewayUrl}/auth/token`, {
        userId: user.id,
        name: user.name,
        email: user.email,
        tier: user.tier
      })
    );
    this.jwtToken = res.token;
  }

  private authHeaders(extra?: Record<string, string>): HttpHeaders {
    const map: Record<string, string> = { ...(extra ?? {}) };
    if (this.jwtToken) map['Authorization'] = `Bearer ${this.jwtToken}`;
    return new HttpHeaders(map);
  }

  async getUsers(): Promise<User[]> {
    return firstValueFrom(this.http.get<User[]>(`${this.gatewayUrl}/users`));
  }

  async getProducts(): Promise<Product[]> {
    return firstValueFrom(this.http.get<Product[]>(`${this.gatewayUrl}/inventory`));
  }

  async restockProduct(id: number, quantity = 5): Promise<Product> {
    return firstValueFrom(
      this.http.post<Product>(`${this.gatewayUrl}/inventory/${id}/restock?quantity=${quantity}`, {})
    );
  }

  async getOrders(): Promise<Order[]> {
    return firstValueFrom(this.http.get<Order[]>(`${this.gatewayUrl}/orders`, { headers: this.authHeaders() }));
  }

  async getOutbox(): Promise<OutboxMessage[]> {
    return firstValueFrom(this.http.get<OutboxMessage[]>(`${this.gatewayUrl}/orders/outbox`, { headers: this.authHeaders() }));
  }

  async getNotifications(): Promise<NotificationLog[]> {
    return firstValueFrom(this.http.get<NotificationLog[]>(`${this.gatewayUrl}/notifications`, { headers: this.authHeaders() }));
  }

  async getChaosMode(): Promise<ChaosMode> {
    const res = await firstValueFrom(this.http.get<{ chaosMode: ChaosMode }>(`${this.gatewayUrl}/users/chaos`));
    return res.chaosMode;
  }

  async setChaosMode(mode: ChaosMode): Promise<ChaosMode> {
    const start = performance.now();
    const res = await firstValueFrom(
      this.http.post<{ chaosMode: ChaosMode }>(`${this.gatewayUrl}/users/chaos?mode=${mode}`, {}, { observe: 'response' })
    );
    this.pushTrace('POST', `/users/chaos?mode=${mode}`, res.status, start, res.headers, `UserService set to ${mode.toUpperCase()}`);
    return res.body?.chaosMode ?? mode;
  }

  async placeOrder(userId: number, productId: number, quantity: number, idempotencyKey: string): Promise<PlaceOrderResult> {
    const start = performance.now();
    const headers = this.authHeaders({ 'Idempotency-Key': idempotencyKey });

    try {
      const res: HttpResponse<Order> = await firstValueFrom(
        this.http.post<Order>(
          `${this.gatewayUrl}/orders`,
          { userId, productId, quantity },
          { headers, observe: 'response' }
        )
      );

      const durationMs = Math.round(performance.now() - start);
      const cid = res.headers.get('X-Correlation-Id') ?? '--------';
      const replay = res.headers.get('X-Idempotent-Replay') === 'true';
      const summary = replay
        ? `Idempotent Replay -> Order #${res.body?.id} (0 duplicates!)`
        : `Order #${res.body?.id} Confirmed ($${res.body?.totalAmount?.toFixed(2)})`;

      this.pushTrace('POST', '/orders', res.status, start, res.headers, summary, idempotencyKey);

      return {
        ok: true,
        status: res.status,
        order: res.body ?? undefined,
        correlationId: cid,
        idempotencyKey,
        idempotentReplay: replay,
        durationMs
      };
    } catch (err) {
      const httpErr = err as HttpErrorResponse;
      const durationMs = Math.round(performance.now() - start);
      const cid = httpErr.headers?.get('X-Correlation-Id') ?? '--------';
      const errBody = httpErr.error as { error?: string; detail?: string; order?: Order } | null;
      const msg = errBody?.error ?? httpErr.message ?? 'Request failed';

      this.pushTrace('POST', '/orders', httpErr.status || 503, start, httpErr.headers, msg, idempotencyKey);

      return {
        ok: false,
        status: httpErr.status || 503,
        order: errBody?.order,
        error: msg,
        correlationId: cid,
        idempotencyKey,
        idempotentReplay: false,
        durationMs
      };
    }
  }

  clearTraces(): void {
    this.traces.set([]);
  }

  private pushTrace(
    method: string,
    path: string,
    status: number,
    startMs: number,
    headers: HttpHeaders | undefined,
    summary: string,
    idempotencyKey?: string
  ): void {
    const cid = headers?.get('X-Correlation-Id') ?? '--------';
    const replay = headers?.get('X-Idempotent-Replay') === 'true';
    const entry: TraceEntry = {
      id: crypto.randomUUID(),
      timestamp: new Date().toLocaleTimeString(),
      method,
      path,
      status,
      durationMs: Math.round(performance.now() - startMs),
      correlationId: cid,
      idempotencyKey,
      idempotentReplay: replay,
      summary
    };
    this.traces.update(list => [entry, ...list].slice(0, 20));
  }
}
