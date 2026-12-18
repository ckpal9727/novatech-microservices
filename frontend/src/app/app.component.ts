import { CommonModule } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import {
  CartItem,
  ChaosMode,
  NotificationLog,
  Order,
  OutboxMessage,
  Product,
  User
} from './models/store.models';
import { PlaceOrderResult, StoreApiService } from './services/store-api.service';

type ActiveTab = 'store' | 'orders' | 'lab';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './app.component.html',
  styleUrl: './app.component.css'
})
export class AppComponent implements OnInit {
  readonly api = inject(StoreApiService);

  readonly activeTab = signal<ActiveTab>('store');
  readonly users = signal<User[]>([]);
  readonly selectedUserId = signal<number>(1);
  readonly products = signal<Product[]>([]);
  readonly orders = signal<Order[]>([]);
  readonly notifications = signal<NotificationLog[]>([]);
  readonly outbox = signal<OutboxMessage[]>([]);
  readonly chaosMode = signal<ChaosMode>('normal');

  readonly searchQuery = signal<string>('');
  readonly selectedCategory = signal<string>('All');
  readonly cart = signal<CartItem[]>([]);
  readonly cartOpen = signal<boolean>(false);

  readonly isLoading = signal<boolean>(false);
  readonly isCheckingOut = signal<boolean>(false);
  readonly lastCheckoutResult = signal<PlaceOrderResult | null>(null);
  readonly lastCheckoutItem = signal<{ productId: number; quantity: number } | null>(null);
  readonly toastMessage = signal<{ text: string; type: 'success' | 'error' | 'info' } | null>(null);

  readonly categories = computed(() => {
    const cats = new Set(this.products().map(p => p.category));
    return ['All', ...Array.from(cats)];
  });

  readonly filteredProducts = computed(() => {
    const q = this.searchQuery().trim().toLowerCase();
    const cat = this.selectedCategory();
    return this.products().filter(p => {
      const matchesCat = cat === 'All' || p.category === cat;
      const matchesSearch =
        !q ||
        p.name.toLowerCase().includes(q) ||
        p.description.toLowerCase().includes(q) ||
        p.sku.toLowerCase().includes(q);
      return matchesCat && matchesSearch;
    });
  });

  readonly cartCount = computed(() =>
    this.cart().reduce((sum, item) => sum + item.quantity, 0)
  );

  readonly cartSubtotal = computed(() =>
    this.cart().reduce((sum, item) => sum + item.product.price * item.quantity, 0)
  );

  readonly activeUser = computed(() =>
    this.users().find(u => u.id === this.selectedUserId()) ?? null
  );

  ngOnInit(): void {
    void this.refreshAll();
  }

  async refreshAll(): Promise<void> {
    this.isLoading.set(true);
    try {
      const users = await this.api.getUsers();
      this.users.set(users);
      if (users.length > 0 && !users.some(u => u.id === this.selectedUserId())) {
        this.selectedUserId.set(users[0].id);
      }
      const active = users.find(u => u.id === this.selectedUserId()) ?? users[0];
      if (active) await this.api.authenticateUser(active);

      const [productsRes, ordersRes, notificationsRes, outboxRes, chaosRes] = await Promise.allSettled([
        this.api.getProducts(),
        this.api.getOrders(),
        this.api.getNotifications(),
        this.api.getOutbox(),
        this.api.getChaosMode()
      ]);
      if (productsRes.status === 'fulfilled') this.products.set(productsRes.value);
      if (ordersRes.status === 'fulfilled') this.orders.set(ordersRes.value);
      if (notificationsRes.status === 'fulfilled') this.notifications.set(notificationsRes.value);
      if (outboxRes.status === 'fulfilled') this.outbox.set(outboxRes.value);
      if (chaosRes.status === 'fulfilled') this.chaosMode.set(chaosRes.value);
    } catch {
      this.showToast('Could not reach ApiGateway on http://localhost:5100. Make sure Docker containers are running.', 'error');
    } finally {
      this.isLoading.set(false);
    }
  }

  async selectUser(userId: number): Promise<void> {
    this.selectedUserId.set(userId);
    const user = this.users().find(u => u.id === userId);
    if (user) {
      await this.api.authenticateUser(user);
      this.showToast(`Signed in as ${user.name} (JWT refreshed)`, 'info');
    }
  }

  async refreshLiveFeeds(): Promise<void> {
    try {
      const [productsRes, ordersRes, notificationsRes, outboxRes] = await Promise.allSettled([
        this.api.getProducts(),
        this.api.getOrders(),
        this.api.getNotifications(),
        this.api.getOutbox()
      ]);
      if (productsRes.status === 'fulfilled') this.products.set(productsRes.value);
      if (ordersRes.status === 'fulfilled') this.orders.set(ordersRes.value);
      if (notificationsRes.status === 'fulfilled') this.notifications.set(notificationsRes.value);
      if (outboxRes.status === 'fulfilled') this.outbox.set(outboxRes.value);
    } catch {
      // Ignore background refresh error
    }
  }

  addToCart(product: Product): void {
    if (product.stock <= 0) return;
    this.cart.update(items => {
      const idx = items.findIndex(i => i.product.id === product.id);
      if (idx >= 0) {
        const current = items[idx];
        if (current.quantity >= product.stock) return items;
        const copy = [...items];
        copy[idx] = { ...current, quantity: current.quantity + 1 };
        return copy;
      }
      return [...items, { product, quantity: 1 }];
    });
    this.showToast(`Added ${product.name} to cart`, 'info');
  }

  updateCartQuantity(productId: number, delta: number): void {
    this.cart.update(items =>
      items
        .map(item => {
          if (item.product.id !== productId) return item;
          const nextQty = Math.min(item.product.stock, item.quantity + delta);
          return { ...item, quantity: nextQty };
        })
        .filter(item => item.quantity > 0)
    );
  }

  removeFromCart(productId: number): void {
    this.cart.update(items => items.filter(i => i.product.id !== productId));
  }

  async buyNow(product: Product): Promise<void> {
    if (product.stock <= 0 || this.isCheckingOut()) return;
    this.cartOpen.set(true);
    await this.executeOrder(product.id, 1, crypto.randomUUID(), false);
  }

  async checkoutCart(): Promise<void> {
    const items = this.cart();
    if (items.length === 0 || this.isCheckingOut()) return;

    this.isCheckingOut.set(true);
    try {
      for (const item of items) {
        const res = await this.executeOrder(item.product.id, item.quantity, crypto.randomUUID(), true);
        if (res.ok) {
          this.removeFromCart(item.product.id);
        }
      }
    } finally {
      this.isCheckingOut.set(false);
    }
  }

  async retryLastOrderSameKey(): Promise<void> {
    const last = this.lastCheckoutResult();
    const item = this.lastCheckoutItem();
    if (!last || !item || this.isCheckingOut()) return;
    await this.executeOrder(item.productId, item.quantity, last.idempotencyKey, false);
  }

  async runConcurrentIdempotencyDemo(): Promise<void> {
    const target = this.products().find(p => p.price < 5000 && p.stock > 0) ?? this.products()[0];
    if (!target) return;
    const sharedKey = `demo-${crypto.randomUUID().slice(0, 8)}`;
    this.showToast(`Firing 3 parallel POST /orders with key '${sharedKey}'...`, 'info');

    await Promise.all([
      this.api.placeOrder(this.selectedUserId(), target.id, 1, sharedKey),
      this.api.placeOrder(this.selectedUserId(), target.id, 1, sharedKey),
      this.api.placeOrder(this.selectedUserId(), target.id, 1, sharedKey)
    ]);

    await this.refreshLiveFeeds();
    setTimeout(() => void this.refreshLiveFeeds(), 2400);
  }

  private async executeOrder(
    productId: number,
    quantity: number,
    idempotencyKey: string,
    skipBusyGuard: boolean
  ): Promise<PlaceOrderResult> {
    if (!skipBusyGuard) this.isCheckingOut.set(true);
    try {
      const res = await this.api.placeOrder(this.selectedUserId(), productId, quantity, idempotencyKey);
      this.lastCheckoutResult.set(res);
      this.lastCheckoutItem.set({ productId, quantity });

      if (res.ok) {
        this.showToast(
          res.idempotentReplay
            ? `Idempotent Replay: returned Order #${res.order?.id} (no duplicate created!)`
            : `Order #${res.order?.id} confirmed! Correlation ID: ${res.correlationId}`,
          'success'
        );
      } else {
        this.showToast(`Order blocked (${res.status}): ${res.error}`, 'error');
      }

      await this.refreshLiveFeeds();
      // Poll once after 2.4s so Outbox -> RabbitMQ -> Notification Inbox update appears live
      setTimeout(() => void this.refreshLiveFeeds(), 2400);
      return res;
    } finally {
      if (!skipBusyGuard) this.isCheckingOut.set(false);
    }
  }

  async setChaos(mode: ChaosMode): Promise<void> {
    try {
      const updated = await this.api.setChaosMode(mode);
      this.chaosMode.set(updated);
      this.showToast(`UserService chaos mode switched to ${updated.toUpperCase()}`, 'info');
    } catch {
      this.showToast('Failed to update chaos mode', 'error');
    }
  }

  async restock(product: Product): Promise<void> {
    await this.api.restockProduct(product.id, 5);
    await this.refreshLiveFeeds();
    this.showToast(`Restocked +5 units for ${product.name}`, 'success');
  }

  getCategoryGlyph(category: string): string {
    switch (category.toLowerCase()) {
      case 'laptops': return '💻';
      case 'audio': return '🎧';
      case 'peripherals': return '⌨️';
      case 'monitors': return '🖥️';
      case 'accessories': return '🔌';
      case 'workstations': return '⚡';
      default: return '📦';
    }
  }

  private showToast(text: string, type: 'success' | 'error' | 'info'): void {
    this.toastMessage.set({ text, type });
    setTimeout(() => {
      if (this.toastMessage()?.text === text) {
        this.toastMessage.set(null);
      }
    }, 4500);
  }
}
