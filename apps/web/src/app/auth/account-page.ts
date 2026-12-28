import { HttpErrorResponse, httpResource } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AccountLayout } from './account-layout';
import { AuthSession } from './auth-session';

@Component({
  imports: [AccountLayout, RouterLink],
  template: `
    <app-account-layout heading="Tổng quan tài khoản">
      @if (deleted()) {
        <div class="card">
          <p role="status">Tài khoản của bạn đã được xóa.</p>
          <a class="button secondary" routerLink="/">Về trang chủ</a>
        </div>
      } @else if (auth.accessToken()) {
        <section class="feature-card" aria-labelledby="account-email">
          <div class="panel-heading">
            <div>
              <p>Bảo mật</p>
              <h2 id="account-email">Xác thực email</h2>
            </div>
            @if (emailStatus.hasValue()) {
              <span class="panel-status">{{ emailStatus.value().emailVerified ? 'Đã xác thực' : 'Chưa xác thực' }}</span>
            }
          </div>
          <div class="panel-body">
            @if (emailStatus.hasValue() && emailStatus.value().emailVerified) {
              <p>Email của bạn đã được xác thực. Bạn có thể nâng cấp trong mục Gói đăng ký.</p>
            } @else if (emailStatus.hasValue()) {
              <p>Xác thực email để nâng cấp Premium.</p>
              <button type="button" class="button secondary" (click)="resend()" [disabled]="resending()">
                Gửi lại email xác thực
              </button>
              @if (verificationMessage()) { <p role="status">{{ verificationMessage() }}</p> }
            } @else if (emailStatus.error()) {
              <p role="alert">Không tải được trạng thái xác thực email.</p>
              <button type="button" class="button secondary" (click)="emailStatus.reload()">Thử lại</button>
            } @else {
              <p role="status">Đang kiểm tra trạng thái email…</p>
            }
          </div>
        </section>
        <section class="card quick-links" aria-labelledby="account-links">
          <h2 id="account-links">Liên kết nhanh</h2>
          <a routerLink="/account/subscription">Quản lý gói đăng ký <span aria-hidden="true">↗</span></a>
          <a routerLink="/forgot-password">Đặt lại mật khẩu <span aria-hidden="true">↗</span></a>
          <a routerLink="/privacy">Quyền riêng tư <span aria-hidden="true">↗</span></a>
        </section>
        <section class="card" aria-labelledby="account-sessions">
          <h2 id="account-sessions">Phiên đăng nhập</h2>
          <p>Kết thúc phiên đăng nhập trên mọi thiết bị, kể cả thiết bị này.</p>
          @if (logoutError()) { <p role="alert">{{ logoutError() }}</p> }
          <button class="button secondary" type="button" (click)="logoutAll()" [disabled]="auth.busy()">
            Đăng xuất khỏi tất cả thiết bị
          </button>
        </section>
        <section class="card" aria-labelledby="delete-account">
          <h2 id="delete-account">Xóa tài khoản</h2>
          <p>Hồ sơ, My List và tiến độ xem sẽ bị xóa vĩnh viễn. Các phiên đăng nhập kết thúc và gói Premium đang dùng sẽ bị hủy ngay.</p>
          <form class="delete-form" (submit)="remove($event, password)">
            <label>Mật khẩu hiện tại <input #password type="password" required maxlength="128" autocomplete="current-password"></label>
            <label class="remember"><input type="checkbox" required> Tôi hiểu rằng thao tác này không thể hoàn tác.</label>
            @if (message()) { <p role="alert">{{ message() }}</p> }
            <button class="button secondary danger" type="submit" [disabled]="auth.busy()">Xóa tài khoản</button>
          </form>
        </section>
      } @else if (auth.busy()) {
        <p class="notice" role="status">Đang kiểm tra phiên đăng nhập…</p>
      } @else {
        <div class="card">
          @if (loggedOut()) { <p role="status">Đã đăng xuất khỏi tất cả thiết bị.</p> }
          <p>Đăng nhập để quản lý tài khoản.</p>
          <a class="button primary" routerLink="/login">Đăng nhập</a>
        </div>
      }
    </app-account-layout>
  `,
})
export class AccountPage {
  protected readonly auth = inject(AuthSession);
  protected readonly deleted = signal(false);
  protected readonly loggedOut = signal(false);
  protected readonly logoutError = signal('');
  protected readonly message = signal('');
  protected readonly resending = signal(false);
  protected readonly verificationMessage = signal('');
  protected readonly emailStatus = httpResource<{ emailVerified: boolean }>(() => {
    const token = this.auth.accessToken();
    return token ? { url: '/api/auth/me', headers: { Authorization: 'Bearer ' + token } } : undefined;
  });

  protected async resend() {
    if (this.resending()) return;
    this.resending.set(true);
    try {
      await this.auth.resendVerification();
      this.verificationMessage.set('Hãy kiểm tra hộp thư để lấy liên kết xác thực.');
      this.emailStatus.reload();
    } catch (error) {
      this.verificationMessage.set(error instanceof HttpErrorResponse
        ? error.error?.title || 'Không thể gửi email xác thực. Vui lòng thử lại.'
        : 'Không thể gửi email xác thực. Vui lòng thử lại.');
    } finally {
      this.resending.set(false);
    }
  }

  protected async logoutAll() {
    if (this.auth.busy()) return;
    this.logoutError.set('');
    try {
      await this.auth.logoutAll();
      this.loggedOut.set(true);
    } catch {
      this.logoutError.set('Không thể đăng xuất khỏi tất cả thiết bị. Vui lòng thử lại.');
    }
  }

  protected async remove(event: SubmitEvent, password: HTMLInputElement) {
    event.preventDefault();
    if (this.auth.busy() || !this.auth.accessToken()) return;
    this.message.set('');
    try {
      await this.auth.deleteAccount(password.value);
      this.deleted.set(true);
    } catch (error) {
      this.message.set(error instanceof HttpErrorResponse && typeof error.error?.title === 'string'
        ? error.error.title : 'Không thể xóa tài khoản. Vui lòng thử lại.');
    } finally {
      password.value = '';
    }
  }
}
