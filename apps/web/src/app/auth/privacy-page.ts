import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';

@Component({
  imports: [RouterLink],
  template: `
    <article class="content browse" style="max-width: 46rem">
      <h1>Privacy</h1>
      <h2>Data we use</h2>
      <p>K-Flex uses your email address to identify your account. We store a password hash and session records
        to sign you in. We store your profiles, saved films and viewing progress so you can pick up where you left off.</p>
      <h2>Cookies and payments</h2>
      <p>We use a session cookie to keep you signed in. The site uses IP addresses to limit repeated sign-in attempts.
        The payment provider processes sandbox payments. K-Flex stores subscription references and status rather than card details.</p>
      <h2>Deleting your data</h2>
      <p>Use <a class="back-link" routerLink="/account"><u>Account settings</u></a> to delete your account, profiles,
        saved films, viewing progress and sessions. Account deletion cancels an active subscription.
        Existing backup copies and records held by the payment provider follow their own retention periods.</p>
    </article>
  `,
})
export class PrivacyPage {}
