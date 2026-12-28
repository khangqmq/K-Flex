import { HttpClient, HttpParams } from '@angular/common/http';
import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { catchError, map, of, startWith, switchMap } from 'rxjs';
import { MoviePage } from './catalog-api';
import { MovieGrid } from './movie-grid';
import { Pagination } from './pagination';

@Component({
  selector: 'app-search-page',
  imports: [MovieGrid, Pagination],
  template: `
    <section class="content browse">
      <h1>Search films</h1>
      @let state = search();
      @if (state) {
        @if (!state.query) {
          <p class="muted">Enter a film title or a word from its description.</p>
        } @else {
          <p class="muted">Results for “{{ state.query }}”</p>
          @let page = state.page;
          @if (page === 'error') {
            <p role="alert">Search could not be completed. Try another query or try again shortly.</p>
          } @else if (page) {
            @if (page.items.length) {
              <app-movie-grid [movies]="page.items" />
            } @else {
              <p>No films found.</p>
            }
            @if (page.items.length || state.after) {
              <app-pagination [nextCursor]="page.nextCursor" />
            }
          } @else {
            <p role="status">Searching…</p>
          }
        }
      }
    </section>
  `,
})
export class SearchPage {
  private readonly http = inject(HttpClient);
  protected readonly search = toSignal(inject(ActivatedRoute).queryParamMap.pipe(
    switchMap((params) => {
      const query = params.get('q')?.trim() ?? '';
      const after = params.get('after');
      if (query.length < 2) {
        return of({ query: '', after, page: null });
      }
      let httpParams = new HttpParams().set('q', query);
      if (after) httpParams = httpParams.set('after', after);
      return this.http.get<MoviePage>('/api/search', { params: httpParams }).pipe(
        map(page => ({ query, after, page })),
        catchError(() => of({ query, after, page: 'error' as const })),
        startWith({ query, after, page: null }),
      );
    }),
  ));
}
