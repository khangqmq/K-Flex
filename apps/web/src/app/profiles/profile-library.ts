import { Component, computed, inject, input, signal } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { catchError, firstValueFrom, map, of, switchMap } from 'rxjs';
import { MovieGrid } from '../catalog/movie-grid';
import { ProfilesApi, profileError } from './profiles-api';

@Component({
  selector: 'app-profile-library',
  imports: [MovieGrid, RouterLink],
  template: `
    <section class="collection">
      <h3>{{ watching() ? 'Continue Watching' : 'My List' }}</h3>
      @let result = movies();
      @if (result === 'error') {
        <p role="alert">Films could not be loaded.</p>
      } @else if (result) {
        @if (result.items.length) {
          <app-movie-grid [movies]="result.items" [removable]="!watching()" [removing]="removing()"
                          (removeMovie)="remove($event)" />
        } @else {
          <p class="muted">{{ watching() ? 'No unfinished films yet.' : 'No saved films on this page.' }}</p>
          @if (!watching()) { <a class="button secondary" routerLink="/movies">Browse films</a> }
        }
        @if (cursor() || result.nextCursor) {
          <div class="profile-pagination">
            @if (cursor()) { <button class="button secondary" type="button" (click)="page(null)">First page</button> }
            @if (result.nextCursor; as next) {
              <button class="button secondary" type="button" (click)="page(next)">Next page</button>
            }
          </div>
        }
      } @else {
        <p role="status">Loading films…</p>
      }
      @if (error(); as message) { <p role="alert">{{ message }}</p> }
    </section>
  `,
})
export class ProfileLibrary {
  private readonly api = inject(ProfilesApi);
  readonly profileId = input.required<string>();
  readonly watching = input(false);
  private readonly position = signal<{ id: string; after: string | null } | null>(null);
  private readonly revision = signal(0);
  protected readonly removing = signal<string | null>(null);
  private readonly failure = signal<{ id: string; message: string } | null>(null);
  protected readonly error = computed(() => {
    const failure = this.failure();
    return failure?.id === this.profileId() ? failure.message : '';
  });
  protected readonly cursor = computed(() => {
    const position = this.position();
    return position?.id === this.profileId() ? position.after : null;
  });
  private readonly query = computed(() => ({
    id: this.profileId(), watching: this.watching(), after: this.cursor(), revision: this.revision(),
  }));
  private readonly response = toSignal(toObservable(this.query).pipe(
    switchMap(query => this.api.movies(query.id, query.watching, query.after).pipe(
      catchError(() => of('error' as const)), map(result => ({ query, result })),
    )),
  ));
  protected readonly movies = computed(() => {
    const response = this.response();
    return response?.query === this.query() ? response.result : undefined;
  });

  protected page(after: string | null) {
    this.failure.set(null);
    this.position.set({ id: this.profileId(), after });
  }

  protected async remove(movieId: string) {
    if (this.removing()) return;
    const id = this.profileId();
    this.removing.set(movieId);
    this.failure.set(null);
    try {
      await firstValueFrom(this.api.remove(id, movieId));
      if (this.profileId() === id) this.revision.update(value => value + 1);
    } catch (error) {
      this.failure.set({ id, message: profileError(error, 'The film could not be removed. Try again.') });
    } finally {
      this.removing.set(null);
    }
  }
}
