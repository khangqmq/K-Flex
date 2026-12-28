import { Component, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { MovieCard } from './catalog-api';

@Component({
  selector: 'app-movie-grid',
  imports: [RouterLink],
  template: `
    <ul class="movie-grid">
      @for (movie of movies(); track movie.id) {
        <li>
          <a class="movie-card" [routerLink]="['/movies', movie.id]">
            <div class="movie-art">
              @if (movie.posterPath; as poster) { <img [src]="poster" alt="" loading="lazy" decoding="async"> }
            </div>
            <div class="movie-caption">
              <strong>{{ movie.title }}</strong>
              @if (movie.releaseYear) { <span>{{ movie.releaseYear }}</span> }
              @if (movie.positionMs; as position) { <span>Watched {{ formatPosition(position) }}</span> }
              @if (movie.reason; as reason) { <span>{{ reason }}</span> }
            </div>
          </a>
          @if (removable()) {
            <button type="button" class="button secondary movie-remove" [disabled]="removing() !== null"
                    [attr.aria-label]="'Remove ' + movie.title + ' from My List'"
                    (click)="removeMovie.emit(movie.id)">Remove</button>
          }
        </li>
      }
    </ul>
  `,
})
export class MovieGrid {
  readonly movies = input.required<(MovieCard & { positionMs?: number | null; reason?: string })[]>();
  readonly removable = input(false);
  readonly removing = input<string | null>(null);
  readonly removeMovie = output<string>();

  protected formatPosition(milliseconds: number) {
    const seconds = Math.floor(milliseconds / 1000);
    return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
  }
}
