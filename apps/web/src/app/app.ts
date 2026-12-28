import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { catchError, map, of, switchMap, timer } from 'rxjs';
import { AuthSession } from './auth/auth-session';
import { MovieCard } from './catalog/catalog-api';
import { ProfileMenu } from './profiles/profile-menu';

@Component({
  selector: 'app-root',
  imports: [RouterLink, RouterLinkActive, RouterOutlet, ProfileMenu],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  private readonly router = inject(Router);
  private readonly http = inject(HttpClient);
  protected readonly auth = inject(AuthSession);
  private readonly suggestionQuery = signal('');
  protected readonly activeSuggestion = signal(-1);
  protected readonly searchQuery = toSignal(
    this.router.routerState.root.queryParamMap.pipe(map(params => params.get('q') ?? '')),
    { initialValue: '' },
  );
  private readonly suggestionResponse = toSignal(toObservable(this.suggestionQuery).pipe(
    switchMap(query => query
      ? timer(120).pipe(
          switchMap(() => this.http.get<MovieCard[]>('/api/search/suggestions', { params: { q: query } })),
          map(items => ({ query, items })),
          catchError(() => of(null)),
        )
      : of(null)),
  ));
  protected readonly suggestions = computed(() => {
    const response = this.suggestionResponse();
    return response && response.query === this.suggestionQuery() ? response.items : [];
  });

  protected updateSuggestions(value: string) {
    this.activeSuggestion.set(-1);
    this.suggestionQuery.set(value.trim());
  }

  protected closeSuggestions() {
    this.updateSuggestions('');
  }

  protected openMovie(id: string) {
    this.closeSuggestions();
    void this.router.navigate(['/movies', id]);
  }

  protected searchKey(event: KeyboardEvent, value: string) {
    if (event.isComposing) return;
    if (event.key === 'Escape' && this.suggestionQuery()) {
      event.preventDefault();
      this.closeSuggestions();
      return;
    }

    const items = this.suggestions();
    const active = this.activeSuggestion();
    if (event.key === 'Enter' && items[active]) {
      event.preventDefault();
      this.openMovie(items[active].id);
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      if (!items.length) {
        if (!this.suggestionQuery()) this.updateSuggestions(value);
        return;
      }
      event.preventDefault();
      const step = event.key === 'ArrowDown' ? 1 : -1;
      const start = active < 0 && step === -1 ? 0 : active;
      const next = (start + step + items.length) % items.length;
      this.activeSuggestion.set(next);
      document.getElementById(`movie-suggestion-${next}`)?.scrollIntoView?.({ block: 'nearest' });
    }
  }

  protected search(event: SubmitEvent, value: string) {
    event.preventDefault();
    this.closeSuggestions();
    const q = value.trim();
    if (q.length >= 2) {
      void this.router.navigate(['/search'], { queryParams: { q } });
    }
  }
}
