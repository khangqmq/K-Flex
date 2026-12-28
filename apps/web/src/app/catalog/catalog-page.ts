import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { catchError, map, of, startWith, switchMap } from 'rxjs';
import { ProfilesApi } from '../profiles/profiles-api';
import { CatalogApi, MovieFilters } from './catalog-api';
import { MovieGrid } from './movie-grid';
import { MovieRecommendations } from './movie-recommendations';
import { Pagination } from './pagination';

@Component({
  selector: 'app-catalog',
  imports: [MovieGrid, MovieRecommendations, Pagination, RouterLink],
  templateUrl: './catalog-page.html',
})
export class CatalogPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(CatalogApi);
  protected readonly browsing = this.route.snapshot.routeConfig?.path === 'movies';
  protected readonly activeProfile = this.browsing ? undefined : inject(ProfilesApi).active;
  private readonly selection = this.route.queryParamMap.pipe(map((params) => ({
    filters: {
      genre: params.get('genre'),
      type: params.get('type'),
      country: params.get('country')?.toUpperCase() ?? null,
      year: params.get('year'),
    } satisfies MovieFilters,
    after: params.get('after'),
  })));
  protected readonly selected = toSignal(this.selection);
  protected readonly home = this.browsing
    ? undefined
    : toSignal(this.api.home().pipe(catchError(() => of('error' as const))));
  protected readonly filters = this.browsing
    ? toSignal(this.api.filters().pipe(catchError(() => of('error' as const))))
    : undefined;
  protected readonly page = this.browsing
    ? toSignal(this.selection.pipe(switchMap(({ filters, after }) =>
        this.api.movies(filters, after).pipe(catchError(() => of('error' as const)), startWith(undefined))
      )))
    : undefined;

  protected setFilter(name: 'country' | 'year', value: string) {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { [name]: value || null, after: null, page: null },
      queryParamsHandling: 'merge',
    });
  }
}
