import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, inject, input, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { AuthSession } from '../auth/auth-session';

interface Upload {
  assetId: string;
  uploadUrl: string;
  contentType: string;
}

@Component({
  selector: 'app-movie-upload',
  template: `
    <details class="content">
      <summary>Upload video</summary>
      <form (submit)="upload($event, file)">
        <label>Video file <input #file type="file" accept="video/*,.mkv" required [disabled]="busy() || !!pending()"></label>
        <button class="button primary" type="submit" [disabled]="busy() || !!pending()">Upload video</button>
      </form>
      @if (pending()) {
        <button class="button secondary" type="button" (click)="finish()" [disabled]="busy()">Confirm upload</button>
      }
      @if (status()) { <p role="status">{{ status() }}</p> }
      @if (error()) { <p role="alert">{{ error() }}</p> }
      @if (statusUnavailable()) {
        <button class="button secondary" type="button" (click)="refreshStatus()">Check video status</button>
      }
    </details>
  `,
  styles: `
    details { max-width: 36rem; padding: 1rem; margin-block: 1.5rem; border: 1px solid #46513f; border-radius: .5rem; }
    summary { cursor: pointer; font-weight: 700; }
    form, label { display: grid; gap: .6rem; }
    form { gap: 1rem; padding-block: 1rem; }
    input { width: 100%; font: inherit; color: var(--text); }
    button { justify-self: start; cursor: pointer; }
    button:disabled { opacity: .6; cursor: default; }
  `,
})
export class MovieUpload {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthSession);
  private readonly destroy = inject(DestroyRef);
  readonly movieId = input.required<string>();
  protected readonly busy = signal(false);
  protected readonly status = signal('');
  protected readonly error = signal('');
  protected readonly pending = signal('');
  protected readonly statusUnavailable = signal(false);
  private assetId = '';
  private poll?: ReturnType<typeof setTimeout>;

  constructor() {
    this.destroy.onDestroy(() => clearTimeout(this.poll));
  }

  protected async upload(event: SubmitEvent, input: HTMLInputElement) {
    event.preventDefault();
    if (this.busy() || this.pending() || this.auth.role() !== 'admin') return;
    const file = input.files?.[0];
    if (!file?.size) {
      this.error.set('Choose a video file that is not empty.');
      return;
    }

    this.busy.set(true);
    this.error.set('');
    this.statusUnavailable.set(false);
    this.status.set('Uploading video…');
    this.assetId = '';
    clearTimeout(this.poll);
    try {
      const upload = await firstValueFrom(this.http.post<Upload>(
        `/api/admin/media/movies/${encodeURIComponent(this.movieId())}/uploads`,
        { sizeBytes: file.size }, this.options(),
      ));
      await firstValueFrom(this.http.put(upload.uploadUrl, file, {
        headers: { 'Content-Type': upload.contentType }, responseType: 'text', credentials: 'omit',
      }));
      input.value = '';
      this.pending.set(upload.assetId);
      await this.complete(upload.assetId);
    } catch (error) {
      this.status.set('');
      this.error.set(error instanceof HttpErrorResponse && error.status === 400 && typeof error.error?.title === 'string'
        ? error.error.title
        : 'The video could not be uploaded. Try again.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async finish() {
    if (!this.pending() || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await this.complete(this.pending());
    } finally {
      this.busy.set(false);
    }
  }

  protected async refreshStatus() {
    const assetId = this.assetId;
    this.error.set('');
    this.statusUnavailable.set(false);
    try {
      const { state } = await firstValueFrom(this.http.get<{ state: string }>(this.assetUrl(assetId), this.options()));
      if (this.destroy.destroyed || assetId !== this.assetId) return;
      switch (state) {
        case 'ready':
          this.status.set('Video ready');
          return;
        case 'failed':
          this.status.set('Video conversion failed. Upload the video again.');
          return;
        case 'abandoned':
          this.status.set('The upload expired. Upload the video again.');
          return;
        case 'uploaded':
          this.status.set('Video queued for conversion…');
          break;
        case 'processing':
          this.status.set('Converting video…');
          break;
        default:
          this.status.set('Waiting for video processing…');
      }
      this.poll = setTimeout(() => void this.refreshStatus(), 3000);
    } catch {
      if (this.destroy.destroyed || assetId !== this.assetId) return;
      this.status.set('');
      this.statusUnavailable.set(true);
      this.error.set('Video status could not be loaded.');
    }
  }

  private async complete(assetId: string) {
    try {
      await firstValueFrom(this.http.post(this.assetUrl(assetId) + '/complete', {}, this.options()));
    } catch (error) {
      this.status.set('');
      if (error instanceof HttpErrorResponse && (error.status === 404 || error.status === 410)) {
        this.pending.set('');
        this.error.set('The upload expired. Upload the video again.');
      } else {
        this.error.set('The file was uploaded. Confirm the upload to queue it for processing.');
      }
      return;
    }
    this.pending.set('');
    this.assetId = assetId;
    if (!this.destroy.destroyed) await this.refreshStatus();
  }

  private assetUrl(id: string) {
    return '/api/admin/media/uploads/' + encodeURIComponent(id);
  }

  private options() {
    return { headers: { Authorization: 'Bearer ' + this.auth.accessToken() } };
  }
}
