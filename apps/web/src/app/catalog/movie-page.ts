import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { catchError, firstValueFrom, of, startWith, switchMap } from 'rxjs';
import { AuthSession } from '../auth/auth-session';
import { ProfilesApi, profileError } from '../profiles/profiles-api';
import { CatalogApi } from './catalog-api';
import { MovieEditor } from './movie-editor';
import { MoviePlayer } from './movie-player';
import { MovieUpload } from './movie-upload';

@Component({
  selector: 'app-movie-page',
  imports: [RouterLink, MovieEditor, MoviePlayer, MovieUpload],
  template: `
    @let result = details();
    @if (result === 'missing' || result === 'error') {
      <section class="content browse">
        <h1>{{ result === 'missing' ? 'Film not found' : 'Film unavailable' }}</h1>
        <a class="button secondary" routerLink="/movies">Browse films</a>
      </section>
    } @else if (result) {
      @let edit = edited();
      @let movie = edit?.id === result.movie.id ? { ...result.movie, ...edit } : result.movie;
      <article class="hero detail">
        @if (result.movie.backdropPath || result.movie.posterPath; as art) {
          <img class="hero-art" [src]="art" alt="" fetchpriority="high">
        }
        <div class="hero-copy content">
          <a class="back-link" routerLink="/movies">← Browse films</a>
          <h1>{{ movie.title }}</h1>
          <p class="film-year">
            {{ result.contentType === 'series' ? 'Series' : 'Movie' }}
            @if (result.movie.releaseYear; as year) {
              <span aria-hidden="true"> · </span><a routerLink="/movies" [queryParams]="{ year }">{{ year }}</a>
            }
            @for (country of result.countries; track country.code) {
              <span aria-hidden="true"> · </span><a routerLink="/movies" [queryParams]="{ country: country.code }">{{ country.name }}</a>
            }
          </p>
          <p class="synopsis">{{ movie.overview }}</p>
          @if (result.genres.length) {
            <nav class="genres" aria-label="Film genres">
              @for (genre of result.genres; track genre.slug) {
                <a routerLink="/movies" [queryParams]="{ genre: genre.slug }">{{ genre.name }}</a>
              }
            </nav>
          }
          @if (result.trailerUrl; as trailer) {
            <a class="button primary" [href]="trailer" target="_blank" rel="noopener noreferrer">Watch trailer <span aria-hidden="true">↗</span></a>
          }
          @if (auth.accessToken()) {
            @if (profiles.active(); as profile) {
              @for (key of [result.movie.id + ':' + profile.id]; track key) {
                <app-movie-player [movieId]="result.movie.id" [profileId]="profile.id" />
              }
              <button type="button" class="button secondary save-movie" [disabled]="saving()"
                      (click)="save(profile.id, result.movie.id)">Add to My List</button>
              @if (feedback(); as message) {
                @if (message.profileId === profile.id && message.movieId === result.movie.id) {
                  <p [attr.role]="message.error ? 'alert' : 'status'">{{ message.text }}</p>
                }
              }
            } @else {
              <a class="button secondary save-movie" routerLink="/profiles">Choose a profile to watch or save films</a>
            }
          } @else if (!auth.busy()) {
            <a class="button secondary save-movie" routerLink="/login">Log in to watch</a>
          }
          <p class="credit">
            {{ result.attribution }}
            @if (result.sourceUrl; as source) {
              <span aria-hidden="true"> · </span><a [href]="source" target="_blank" rel="noopener noreferrer">Source</a>
            }
          </p>
        </div>
      </article>
      @if (auth.accessToken()) {
        <app-movie-editor [movie]="movie" (edited)="edited.set($event)" />
        @if (auth.role() === 'admin') {
          @for (id of [result.movie.id]; track id) {
            <app-movie-upload [movieId]="id" />
          }
        }
      }
    } @else {
      <div class="content browse"><p role="status">Loading film…</p></div>
    }
  `,
})
export class MoviePage {
  private readonly api = inject(CatalogApi);
  protected readonly auth = inject(AuthSession);
  protected readonly profiles = inject(ProfilesApi);
  protected readonly saving = signal(false);
  protected readonly edited = signal<{ id: string; title: string; overview: string } | null>(null);
  protected readonly feedback = signal<{ profileId: string; movieId: string; text: string; error: boolean } | null>(null);
  protected readonly details = toSignal(inject(ActivatedRoute).paramMap.pipe(
    switchMap((params) => {
      const id = params.get('id');
      return id ? this.api.movie(id).pipe(
        catchError((error: HttpErrorResponse) => of(error.status === 404 ? 'missing' as const : 'error' as const)),
        startWith(undefined),
      ) : of('missing' as const);
    }),
  ));

  protected async save(profileId: string, movieId: string) {
    if (this.saving()) return;
    this.saving.set(true);
    this.feedback.set(null);
    try {
      await firstValueFrom(this.profiles.save(profileId, movieId));
      this.feedback.set({ profileId, movieId, text: 'Saved to My List.', error: false });
    } catch (error) {
      this.feedback.set({ profileId, movieId, text: profileError(error, 'The film could not be saved. Try again.'), error: true });
    } finally {
      this.saving.set(false);
    }
  }
}
