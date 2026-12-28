import { Location } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { AuthSession } from './auth-session';

@Component({
  imports: [RouterLink],
  styleUrl: './auth-page.css',
  template: `
    <section class="content browse auth-page">
      <h1>{{ title }}</h1>
      @if (confirmation()) {
        <p role="status">{{ confirmation() }}</p>
        <a class="button primary" routerLink="/login">Log in</a>
      } @else if (mode !== 'forgot' && !token) {
        <p role="alert">This email link is incomplete or invalid.</p>
      } @else {
        <form #form (submit)="submit($event, form)">
          @if (mode === 'forgot') {
            <label>Email <input type="email" name="email" autocomplete="email" required maxlength="254"></label>
          } @else if (mode === 'reset') {
            <label>New password
              <input type="password" name="password" autocomplete="new-password" required minlength="12" maxlength="128"
                     aria-describedby="password-help">
            </label>
            <small id="password-help" class="muted">Use at least 12 characters.</small>
          }
          @if (error()) { <p role="alert">{{ error() }}</p> }
          <button class="button primary" type="submit" [disabled]="submitting()">
            {{ mode === 'forgot' ? 'Send reset link' : title }}
          </button>
        </form>
      }
      @if (!confirmation()) {
        <p>
          @if (mode === 'reset') { <a routerLink="/forgot-password">Request a new reset link</a> }
          @else if (mode === 'verify') { <a routerLink="/account">Manage email verification</a> }
          @else { <a routerLink="/login">Back to log in</a> }
        </p>
      }
    </section>
  `,
})
export class AccountEmailPage {
  private readonly auth = inject(AuthSession);
  private readonly route = inject(ActivatedRoute).snapshot;
  protected readonly mode = this.route.data['mode'] as 'forgot' | 'reset' | 'verify';
  protected readonly title = this.mode === 'forgot' ? 'Forgot password'
    : this.mode === 'reset' ? 'Reset password' : 'Verify email';
  protected readonly token = /^[a-fA-F0-9]{64}$/.test(this.route.fragment ?? '') ? this.route.fragment : null;
  protected readonly confirmation = signal('');
  protected readonly error = signal('');
  protected readonly submitting = signal(false);

  constructor() {
    const location = inject(Location);
    if (this.mode !== 'forgot' && this.route.fragment) {
      const path = this.mode === 'verify' ? '/verify-email' : '/reset-password';
      location.replaceState(path, '', location.getState());
    }
  }

  protected async submit(event: SubmitEvent, form: HTMLFormElement) {
    event.preventDefault();
    if (this.submitting()) return;
    this.submitting.set(true);
    this.error.set('');
    const data = new FormData(form);
    try {
      if (this.mode === 'forgot') {
        this.confirmation.set((await this.auth.forgotPassword(String(data.get('email')).trim())).message);
      } else if (this.token && this.mode === 'verify') {
        await this.auth.verifyEmail(this.token);
        this.confirmation.set('Your email is verified.');
      } else if (this.token) {
        await this.auth.resetPassword(this.token, String(data.get('password')));
        this.confirmation.set('Your password has been reset. Log in with your new password.');
      }
      form.reset();
    } catch (error) {
      this.error.set(error instanceof HttpErrorResponse
        ? error.error?.title || 'Something went wrong. Try again.'
        : 'Something went wrong. Try again.');
    } finally {
      this.submitting.set(false);
    }
  }
}
