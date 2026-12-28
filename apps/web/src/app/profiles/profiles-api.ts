import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, effect, inject, signal } from '@angular/core';
import { AuthSession } from '../auth/auth-session';
import { MovieCard } from '../catalog/catalog-api';

export interface Profile {
  id: string;
  name: string;
}

export type ProfileMovie = MovieCard & { positionMs: number | null };
export type MovieRecommendation = MovieCard & { reason: string };
export interface ProfileMoviePage {
  items: ProfileMovie[];
  nextCursor: string | null;
}

@Injectable({ providedIn: 'root' })
export class ProfilesApi {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthSession);
  private readonly selected = signal<{ accountId: string; profile: Profile } | null>(null);
  readonly active = computed(() => {
    const selection = this.selected();
    return selection && selection.accountId === this.auth.accountId() ? selection.profile : null;
  });
  private readonly url = '/api/profiles';

  constructor() {
    effect(() => {
      if (this.selected()?.accountId !== this.auth.accountId()) this.selected.set(null);
    });
  }

  select(profile: Profile | null) {
    const accountId = this.auth.accountId();
    this.selected.set(profile && accountId ? { accountId, profile } : null);
  }

  list() {
    return this.http.get<Profile[]>(this.url, this.options());
  }

  create(name: string) {
    return this.http.post<Profile>(this.url, { name }, this.options());
  }

  rename(id: string, name: string) {
    return this.http.patch<Profile>(this.profileUrl(id), { name }, this.options());
  }

  delete(id: string) {
    return this.http.delete<void>(this.profileUrl(id), this.options());
  }

  movies(id: string, watching: boolean, after: string | null) {
    return this.http.get<ProfileMoviePage>(this.profileUrl(id) + (watching ? '/continue-watching' : '/my-list'), {
      ...this.options(),
      params: after ? { after } : {},
    });
  }

  recommendations(id: string) {
    return this.http.get<MovieRecommendation[]>(this.profileUrl(id) + '/recommendations', this.options());
  }

  save(profileId: string, movieId: string) {
    return this.http.put<void>(this.movieUrl(profileId, movieId), null, this.options());
  }

  remove(profileId: string, movieId: string) {
    return this.http.delete<void>(this.movieUrl(profileId, movieId), this.options());
  }

  private profileUrl(id: string) {
    return this.url + '/' + encodeURIComponent(id);
  }

  private movieUrl(profileId: string, movieId: string) {
    return this.profileUrl(profileId) + '/my-list/' + encodeURIComponent(movieId);
  }

  private options() {
    return { headers: { Authorization: 'Bearer ' + this.auth.accessToken() } };
  }
}

export function profileError(error: unknown, fallback: string): string {
  return error instanceof HttpErrorResponse && typeof error.error?.title === 'string' && error.status < 500
    ? error.error.title
    : fallback;
}
