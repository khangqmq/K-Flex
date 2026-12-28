import { HttpClient, HttpErrorResponse, httpResource } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AccountLayout } from './account-layout';
import { AuthSession } from './auth-session';

interface Subscription {
  status: 'free' | 'pending' | 'active' | 'past_due' | 'cancel_at_period_end' | 'expired';
  paidThroughAt: string | null;
  premium: boolean;
  checkoutAvailable: boolean;
}

@Component({
  imports: [AccountLayout, RouterLink],
  templateUrl: './subscription-page.html',
})
export class SubscriptionPage {
  private readonly http = inject(HttpClient);
  protected readonly auth = inject(AuthSession);
  private readonly query = toSignal(inject(ActivatedRoute).queryParamMap);
  private readonly dates = new Intl.DateTimeFormat('vi-VN', { dateStyle: 'long' });
  protected readonly busy = signal(false);
  protected readonly billingError = signal('');
  protected readonly labels: Record<Subscription['status'], string> = {
    free: 'Gói miễn phí',
    pending: 'Chờ thanh toán',
    active: 'Đang hoạt động',
    past_due: 'Thanh toán quá hạn',
    cancel_at_period_end: 'Đã lên lịch hủy',
    expired: 'Đã hết hạn',
  };
  protected readonly emailStatus = httpResource<{ emailVerified: boolean }>(() => this.request('/api/auth/me'));
  protected readonly subscription = httpResource<Subscription>(() => this.request('/api/billing/subscription'));

  protected checkoutResult() {
    return this.query()?.get('checkout');
  }

  protected formatDate(date: string) {
    return this.dates.format(new Date(date));
  }

  protected emailVerified() {
    return this.emailStatus.hasValue() && this.emailStatus.value().emailVerified;
  }

  protected canCancel() {
    if (!this.subscription.hasValue()) return false;
    const { status } = this.subscription.value();
    return status === 'active' || status === 'past_due';
  }

  protected async checkout() {
    if (this.busy() || !this.emailVerified() || !this.subscription.hasValue()
        || !this.subscription.value().checkoutAvailable || this.subscription.value().premium) return;
    this.busy.set(true);
    this.billingError.set('');
    try {
      const { url } = await firstValueFrom(this.http.post<{ url: string }>(
        '/api/billing/checkout', {}, { headers: this.authorization() },
      ));
      const destination = new URL(url);
      if (destination.protocol !== 'https:' || destination.host !== 'checkout.stripe.com') {
        throw new Error('Invalid checkout URL');
      }
      window.location.assign(destination.href);
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 403) this.emailStatus.reload();
      this.billingError.set('Không thể mở Stripe Checkout. Vui lòng thử lại.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async cancel() {
    if (this.busy() || !this.canCancel()) return;
    this.busy.set(true);
    this.billingError.set('');
    try {
      await firstValueFrom(this.http.post('/api/billing/cancel', {}, { headers: this.authorization() }));
      this.subscription.reload();
    } catch {
      this.billingError.set('Không thể hủy Premium. Vui lòng thử lại.');
    } finally {
      this.busy.set(false);
    }
  }

  private request(url: string) {
    return this.auth.accessToken() ? { url, headers: this.authorization() } : undefined;
  }

  private authorization() {
    return { Authorization: 'Bearer ' + this.auth.accessToken() };
  }
}
