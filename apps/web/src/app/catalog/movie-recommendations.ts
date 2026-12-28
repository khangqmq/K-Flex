import { Component, inject, input } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { catchError, of, switchMap } from 'rxjs';
import { ProfilesApi } from '../profiles/profiles-api';
import { MovieGrid } from './movie-grid';

@Component({
  selector: 'app-movie-recommendations',
  imports: [MovieGrid],
  template: `
    @if (movies().length) {
      <section class="collection">
        <h2>You may like this</h2>
        <app-movie-grid [movies]="movies()" />
      </section>
    }
  `,
})
export class MovieRecommendations {
  private readonly profiles = inject(ProfilesApi);
  readonly profileId = input.required<string>();
  protected readonly movies = toSignal(toObservable(this.profileId).pipe(
    switchMap(id => this.profiles.recommendations(id).pipe(catchError(() => of([])))),
  ), { initialValue: [] });
}
