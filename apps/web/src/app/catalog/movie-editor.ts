import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { AuthSession } from '../auth/auth-session';
import { Movie } from './catalog-api';

@Component({
  selector: 'app-movie-editor',
  template: `
    @if (canEdit()) {
      <details class="content movie-editor">
        <summary>Edit film</summary>
        <form (submit)="save($event, title.value, overview.value)">
          <label>Title <input #title required maxlength="200" [value]="movie().title"></label>
          <label>Description <textarea #overview rows="5" maxlength="8000" [value]="movie().overview"></textarea></label>
          <button class="button primary" type="submit" [disabled]="saving()">Save changes</button>
          @if (failure()) { <p role="alert">{{ failure() }}</p> }
          @if (confirmation()) { <p role="status">Film updated.</p> }
        </form>
      </details>
    }
  `,
  styles: `
    .movie-editor { max-width: 36rem; padding: 1rem; margin-block: 1.5rem; border: 1px solid #46513f; border-radius: .5rem; }
    summary { cursor: pointer; font-weight: 700; }
    form, label { display: grid; gap: .5rem; }
    form { gap: 1rem; padding-top: 1rem; }
    input, textarea { width: 100%; font: inherit; color: var(--text); background: #1d221c; border: 1px solid #596554; border-radius: .35rem; padding: .6rem; }
    textarea { resize: vertical; }
    button { justify-self: start; border: 0; cursor: pointer; }
    button:disabled { opacity: .6; cursor: default; }
    :is(summary, input, textarea, button):focus-visible { outline: 2px solid var(--accent); outline-offset: 3px; }
  `,
})
export class MovieEditor {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthSession);
  readonly movie = input.required<Movie>();
  readonly edited = output<Pick<Movie, 'id' | 'title' | 'overview'>>();
  protected readonly saving = signal(false);
  protected readonly failure = signal('');
  protected readonly confirmation = signal(false);
  protected readonly canEdit = computed(() => this.auth.role() === 'admin');

  protected async save(event: SubmitEvent, title: string, overview: string) {
    event.preventDefault();
    if (!this.canEdit() || this.saving()) return;
    const id = this.movie().id;
    const edit = { title: title.trim(), overview: overview.trim() };
    this.saving.set(true);
    this.failure.set('');
    this.confirmation.set(false);
    try {
      await firstValueFrom(this.http.patch('/api/admin/catalog/movies/' + encodeURIComponent(id), edit, this.options()));
      this.edited.emit({ id, ...edit });
      if (this.movie().id === id) this.confirmation.set(true);
    } catch (error) {
      if (this.movie().id === id) {
        this.failure.set(error instanceof HttpErrorResponse && error.status === 400
          ? error.error?.title || 'Check the film details.'
          : 'The film could not be updated. Try again.');
      }
    } finally {
      this.saving.set(false);
    }
  }

  private options() {
    return { headers: { Authorization: 'Bearer ' + this.auth.accessToken() } };
  }
}
