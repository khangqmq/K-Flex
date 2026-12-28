import { Component, ElementRef, computed, inject, signal, viewChild } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { catchError, map, of, switchMap } from 'rxjs';
import { AuthSession } from '../auth/auth-session';
import { Profile, ProfilesApi } from './profiles-api';

@Component({
  selector: 'app-profile-menu',
  imports: [RouterLink],
  templateUrl: './profile-menu.html',
  styleUrl: './profile-menu.css',
  host: {
    '(document:click)': 'dismissOutside($event.target)',
    '(focusout)': 'dismissOutside($event.relatedTarget)',
    '(keydown.escape)': 'dismissOnEscape($event)',
  },
})
export class ProfileMenu {
  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly trigger = viewChild.required<ElementRef<HTMLButtonElement>>('trigger');
  protected readonly auth = inject(AuthSession);
  protected readonly profiles = inject(ProfilesApi);
  protected readonly logoutError = signal(false);
  private readonly openedFor = signal<{ accountId: string } | null>(null);
  private readonly query = computed(() => {
    const opened = this.openedFor();
    return opened?.accountId === this.auth.accountId() ? opened : null;
  });
  protected readonly open = computed(() => this.query() !== null);
  private readonly response = toSignal(toObservable(this.query).pipe(
    switchMap(query => query ? this.profiles.list().pipe(
      catchError(() => of('error' as const)),
      map(result => ({ query, result })),
    ) : of(undefined)),
  ));
  protected readonly list = computed(() => {
    const response = this.response();
    return response?.query === this.query() ? response.result : undefined;
  });

  protected toggle() {
    if (this.open()) {
      this.close();
    } else {
      this.load();
    }
  }

  protected load() {
    const accountId = this.auth.accountId();
    if (accountId) {
      this.logoutError.set(false);
      this.openedFor.set({ accountId });
    }
  }

  protected close() {
    this.openedFor.set(null);
  }

  protected choose(profile: Profile) {
    this.profiles.select(profile);
    this.trigger().nativeElement.focus();
    this.close();
  }

  protected dismissOutside(target: EventTarget | null) {
    if (this.open() && target instanceof Node && !this.element.nativeElement.contains(target)) {
      this.close();
    }
  }

  protected dismissOnEscape(event: Event) {
    if (!this.open()) return;
    event.stopPropagation();
    this.trigger().nativeElement.focus();
    this.close();
  }

  protected async logout() {
    this.logoutError.set(false);
    try {
      await this.auth.logout();
      this.close();
    } catch {
      this.logoutError.set(true);
    }
  }

  protected initial(profile: Profile) {
    return Array.from(profile.name)[0]?.toLocaleUpperCase();
  }

  protected tone(profile: Profile) {
    return profile.id.charCodeAt(0) % 4;
  }
}
