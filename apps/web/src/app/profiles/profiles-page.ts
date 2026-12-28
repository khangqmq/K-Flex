import { Component, computed, inject, signal } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Observable, catchError, firstValueFrom, map, of, switchMap } from 'rxjs';
import { AccountLayout } from '../auth/account-layout';
import { AuthSession } from '../auth/auth-session';
import { ProfileLibrary } from './profile-library';
import { Profile, ProfilesApi, profileError } from './profiles-api';

@Component({
  templateUrl: './profiles-page.html',
  imports: [AccountLayout, RouterLink, ProfileLibrary],
})
export class ProfilesPage {
  protected readonly auth = inject(AuthSession);
  protected readonly api = inject(ProfilesApi);
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  private readonly revision = signal(0);
  private readonly query = computed(() => {
    const accountId = this.auth.accountId();
    return accountId ? { accountId, revision: this.revision() } : null;
  });
  private readonly response = toSignal(toObservable(this.query).pipe(
    switchMap(query => query === null ? of(undefined) : this.api.list().pipe(
      catchError(() => of('error' as const)), map(result => ({ query, result })),
    )),
  ));
  protected readonly profiles = computed(() => {
    const response = this.response();
    return response?.query === this.query() ? response.result : undefined;
  });

  protected choose(profile: Profile) {
    this.error.set('');
    this.api.select(profile);
  }

  protected async create(event: SubmitEvent, input: HTMLInputElement) {
    event.preventDefault();
    await this.change(this.api.create(input.value), () => input.value = '');
  }

  protected async rename(event: SubmitEvent, profile: Profile, name: string) {
    event.preventDefault();
    await this.change(this.api.rename(profile.id, name), updated => {
      if (this.api.active()?.id === profile.id) this.api.select(updated);
    });
  }

  protected async delete(profile: Profile) {
    if (!confirm(`Xóa hồ sơ “${profile.name}” cùng danh sách phim đã lưu và tiến độ xem?`)) return;
    await this.change(this.api.delete(profile.id), () => {
      if (this.api.active()?.id === profile.id) this.api.select(null);
    });
  }

  private async change<T>(request: Observable<T>, onSuccess: (value: T) => void) {
    if (this.saving()) return;
    this.saving.set(true);
    this.error.set('');
    try {
      onSuccess(await firstValueFrom(request));
      this.revision.update(value => value + 1);
    } catch (error) {
      this.error.set(profileError(error, 'Không thể cập nhật hồ sơ. Vui lòng thử lại.'));
    } finally {
      this.saving.set(false);
    }
  }
}
