import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom, Observable } from 'rxjs';

interface Access {
  accessToken: string;
  expiresIn: number;
  accountId: string;
  role: 'viewer' | 'admin';
}

@Injectable({ providedIn: 'root' })
export class AuthSession {
  private readonly http = inject(HttpClient);
  private readonly access = signal<Access | null>(null);
  private readonly pending = signal(false);
  private activeRefresh?: Promise<void>;
  private refreshTimer?: ReturnType<typeof setTimeout>;
  private expiryTimer?: ReturnType<typeof setTimeout>;
  readonly accessToken = computed(() => this.access()?.accessToken ?? null);
  readonly accountId = computed(() => this.access()?.accountId ?? null);
  readonly role = computed(() => this.access()?.role ?? null);
  readonly busy = this.pending.asReadonly();

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      clearTimeout(this.refreshTimer);
      clearTimeout(this.expiryTimer);
    });
    void this.refresh();
  }

  register(email: string, password: string, profileName: string) {
    return firstValueFrom(this.http.post<{ message: string }>('/api/auth/register', {
      email, password, profileName,
    }));
  }

  verifyEmail(token: string) {
    return firstValueFrom(this.http.post('/api/auth/verify-email', { token }));
  }

  resendVerification() {
    return firstValueFrom(this.http.post<{ message: string }>('/api/auth/resend-verification', {}, {
      headers: { Authorization: 'Bearer ' + this.accessToken() },
    }));
  }

  forgotPassword(email: string) {
    return firstValueFrom(this.http.post<{ message: string }>('/api/auth/forgot-password', { email }));
  }

  async resetPassword(token: string, password: string) {
    await firstValueFrom(this.http.post('/api/auth/reset-password', { token, password }));
    await this.activeRefresh;
    await this.refresh();
  }

  async login(email: string, password: string, rememberMe: boolean) {
    this.pending.set(true);
    try {
      this.setAccess(await this.withCookieLock(this.http.post<Access>('/api/auth/login', {
        email, password, rememberMe,
      })));
    } finally {
      this.pending.set(false);
    }
  }

  logout() {
    return this.endSession(this.http.post('/api/auth/logout', {}));
  }

  logoutAll() {
    return this.endSession(this.http.post('/api/auth/logout-all', {}, {
      headers: { Authorization: 'Bearer ' + this.accessToken() },
    }));
  }

  deleteAccount(password: string) {
    return this.endSession(this.http.post('/api/auth/account/delete', { password }, {
      headers: { Authorization: 'Bearer ' + this.accessToken() },
    }));
  }

  private async endSession(request: Observable<unknown>) {
    clearTimeout(this.refreshTimer);
    this.pending.set(true);
    try {
      await this.withCookieLock(request);
      this.setAccess(null);
    } catch (error) {
      this.retryRefresh();
      throw error;
    } finally {
      this.pending.set(false);
    }
  }

  private refresh(): Promise<void> {
    if (this.activeRefresh) return this.activeRefresh;
    if (this.pending()) {
      this.retryRefresh();
      return Promise.resolve();
    }
    this.activeRefresh = this.restoreAccess().finally(() => { this.activeRefresh = undefined; });
    return this.activeRefresh;
  }

  private async restoreAccess() {
    this.pending.set(true);
    try {
      this.setAccess(await this.withCookieLock(this.http.post<Access>('/api/auth/refresh', {})));
    } catch (error) {
      if (error instanceof HttpErrorResponse && (error.status === 0 || error.status >= 500)) {
        this.retryRefresh();
      } else {
        this.setAccess(null);
      }
    } finally {
      this.pending.set(false);
    }
  }

  private retryRefresh() {
    this.refreshTimer = setTimeout(() => void this.refresh(), 10_000);
  }

  private withCookieLock<T>(request: Observable<T>): Promise<T> {
    const send = () => firstValueFrom(request);
    // shortcut: browsers without Web Locks may need to sign in again after concurrent refreshes.
    const locks = globalThis.navigator?.locks;
    return locks ? locks.request('k-flex-refresh-cookie', send) : send();
  }

  private setAccess(access: Access | null) {
    clearTimeout(this.refreshTimer);
    clearTimeout(this.expiryTimer);
    this.access.set(access);
    if (access) {
      this.refreshTimer = setTimeout(() => void this.refresh(), (access.expiresIn - 30) * 1000);
      this.expiryTimer = setTimeout(() => this.access.set(null), access.expiresIn * 1000);
    }
  }
}
