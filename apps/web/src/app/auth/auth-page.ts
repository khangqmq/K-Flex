import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { AuthSession } from './auth-session';

@Component({
  imports: [RouterLink],
  templateUrl: './auth-page.html',
  styleUrl: './auth-page.css',
})
export class AuthPage {
  protected readonly auth = inject(AuthSession);
  private readonly route = inject(ActivatedRoute);
  protected readonly registering = this.route.snapshot.data['registering'] === true;
  private readonly router = inject(Router);
  protected readonly submitting = signal(false);
  protected readonly error = signal('');
  protected readonly confirmation = signal('');

  protected async submit(event: SubmitEvent, form: HTMLFormElement) {
    event.preventDefault();
    if (this.submitting() || this.auth.busy()) return;
    this.submitting.set(true);
    this.error.set('');
    const data = new FormData(form);
    const email = String(data.get('email')).trim();
    const password = String(data.get('password'));
    try {
      if (this.registering) {
        const response = await this.auth.register(email, password, String(data.get('profileName')));
        this.confirmation.set(response.message);
        form.reset();
      } else {
        await this.auth.login(email, password, data.has('rememberMe'));
        const next = this.route.snapshot.queryParamMap.get('next');
        await this.router.navigateByUrl(next === 'subscription' ? '/account/subscription' : '/profiles');
      }
    } catch (error) {
      this.error.set(error instanceof HttpErrorResponse
        ? error.error?.title || 'Something went wrong. Try again.'
        : 'Something went wrong. Try again.');
    } finally {
      this.submitting.set(false);
    }
  }
}
