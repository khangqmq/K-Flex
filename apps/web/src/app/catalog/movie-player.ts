import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, ElementRef, inject, input, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import type Hls from 'hls.js';
import { firstValueFrom } from 'rxjs';
import { AuthSession } from '../auth/auth-session';

interface Playback {
  sessionId: string;
  playlistUrl: string;
  positionMs: number;
}

interface Viewing extends Playback {
  accountId: string | null;
  token: string;
  sequence: number;
  ready: boolean;
}

@Component({
  selector: 'app-movie-player',
  imports: [RouterLink],
  host: { '(window:pagehide)': 'stop()' },
  template: `
    <div class="player-actions">
      <button class="button" type="button" [class.primary]="!viewing()" [class.secondary]="viewing()"
              [disabled]="starting() && !viewing()" (click)="viewing() ? stop() : open()">
        {{ viewing() ? 'Close player' : 'Watch film' }}
      </button>
      @if (starting()) { <p role="status">Opening the film…</p> }
      @if (error()) { <p role="alert">{{ error() }}</p> }
      @if (accessDenied()) { <a routerLink="/account/subscription">Manage Premium</a> }
    </div>
    <video #video controls playsinline preload="metadata" crossorigin="anonymous" aria-label="Film player"
           [hidden]="!viewing()" (loadedmetadata)="resume()" (ended)="stop({ completed: true })" (error)="videoError()"></video>
  `,
  styles: `
    .player-actions { margin-block: .7rem; }
    button { cursor: pointer; }
    button:disabled { opacity: .6; cursor: default; }
    :is(button, video):focus-visible { outline: 2px solid var(--accent); outline-offset: 3px; }
    a { color: var(--accent); text-decoration: underline; }
    video { width: 100%; max-height: 65dvh; background: #000; border-radius: .5rem; }
  `,
})
export class MoviePlayer {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthSession);
  private readonly destroy = inject(DestroyRef);
  private readonly player = viewChild.required<ElementRef<HTMLVideoElement>>('video');
  readonly movieId = input.required<string>();
  readonly profileId = input.required<string>();
  protected readonly viewing = signal<Viewing | null>(null);
  protected readonly starting = signal(false);
  protected readonly error = signal('');
  protected readonly accessDenied = signal(false);
  private attempt = 0;
  private closing?: Promise<void>;
  private heartbeat?: ReturnType<typeof setInterval>;
  private hls?: Hls;
  private video?: HTMLVideoElement;

  constructor() {
    this.destroy.onDestroy(() => this.stop());
  }

  protected async open() {
    const token = this.auth.accessToken();
    if (!token || this.viewing() || this.starting()) return;
    const accountId = this.auth.accountId();
    const attempt = ++this.attempt;
    this.starting.set(true);
    this.error.set('');
    this.accessDenied.set(false);
    const video = this.video = this.player().nativeElement;
    try {
      if (this.closing) await this.closing;
      if (this.attempt !== attempt || this.destroy.destroyed) return;
      const key = 'k-flex-playback-device';
      const deviceId = localStorage.getItem(key) ?? crypto.randomUUID();
      localStorage.setItem(key, deviceId);
      const playback = await firstValueFrom(this.http.post<Playback>(
        `/api/playback/movies/${encodeURIComponent(this.movieId())}/sessions`,
        { profileId: this.profileId(), deviceId }, { headers: { Authorization: 'Bearer ' + token } },
      ));
      const viewing: Viewing = { ...playback, accountId, token, sequence: 0, ready: false };
      if (this.attempt !== attempt || this.destroy.destroyed) {
        await this.release(viewing);
        return;
      }

      this.viewing.set(viewing);
      this.heartbeat = setInterval(() => void this.report(viewing, video, false), 10000);
      if (new URL(playback.playlistUrl, window.location.href).origin !== window.location.origin) {
        throw new Error('Invalid playlist origin');
      }
      const nativeHls = Boolean(video.canPlayType('application/vnd.apple.mpegurl'));
      if ('MediaSource' in window || !nativeHls) {
        const { default: HlsPlayer } = await import('hls.js');
        if (this.viewing() !== viewing) return;
        if (HlsPlayer.isSupported()) {
          const hls = this.hls = new HlsPlayer({ startPosition: playback.positionMs / 1000 });
          hls.on(HlsPlayer.Events.ERROR, (_event, data) => {
            if (data.fatal) this.videoError();
          });
          hls.loadSource(playback.playlistUrl);
          hls.attachMedia(video);
          return;
        }
      }
      if (!nativeHls) throw new Error('HLS unavailable');
      video.src = playback.playlistUrl;
    } catch (error) {
      if (this.attempt !== attempt || this.destroy.destroyed) return;
      this.stop();
      const status = error instanceof HttpErrorResponse ? error.status : 0;
      this.accessDenied.set(status === 401 || status === 403);
      this.error.set(this.accessDenied()
        ? 'Full films require a verified email and an active Premium subscription.'
        : status === 409
          ? 'Two devices are already watching. Close a player on another device or wait for its session to expire, then try again.'
          : 'This video is unavailable right now.');
    } finally {
      if (this.attempt === attempt && !this.destroy.destroyed) this.starting.set(false);
    }
  }

  protected resume() {
    const viewing = this.viewing();
    const video = this.video;
    if (!viewing || !video || viewing.ready) return;
    const position = viewing.positionMs / 1000;
    video.currentTime = Number.isFinite(video.duration) ? Math.min(position, video.duration) : position;
    viewing.ready = true;
    void video.play().catch(() => {});
  }

  protected videoError() {
    if (!this.viewing()) return;
    this.stop();
    this.error.set('This video could not be played.');
  }

  protected stop({ completed = false, save = true } = {}) {
    ++this.attempt;
    clearInterval(this.heartbeat);
    const viewing = this.viewing();
    const video = this.video;
    this.viewing.set(null);
    this.starting.set(false);
    if (!viewing || !video) return;

    const saved = viewing.ready && save ? this.report(viewing, video, completed) : Promise.resolve();
    this.closing = saved.then(() => this.release(viewing));
    video.pause();
    this.hls?.destroy();
    this.hls = undefined;
    if (video.hasAttribute('src')) {
      video.removeAttribute('src');
      video.load();
    }
  }

  private async report(viewing: Viewing, video: HTMLVideoElement, completed: boolean) {
    try {
      await firstValueFrom(this.http.post(this.sessionUrl(viewing) + '/progress', {
        positionMs: viewing.ready ? Math.round(video.currentTime * 1000) : viewing.positionMs,
        sequence: ++viewing.sequence,
        completed,
      }, this.options(viewing)));
    } catch (error) {
      if (this.viewing() === viewing && error instanceof HttpErrorResponse
          && [401, 403, 404].includes(error.status)) {
        this.stop({ save: false });
        this.accessDenied.set(error.status !== 404);
        this.error.set('This viewing session has ended. Try opening the film again.');
      }
    }
  }

  private async release(viewing: Viewing) {
    try {
      await firstValueFrom(this.http.delete(this.sessionUrl(viewing), this.options(viewing)));
    } catch {
      // A connection loss leaves the short-lived server lease to expire.
    }
  }

  private sessionUrl(viewing: Viewing) {
    return '/api/playback/sessions/' + encodeURIComponent(viewing.sessionId);
  }

  private options(viewing: Viewing) {
    const currentToken = viewing.accountId === this.auth.accountId() ? this.auth.accessToken() : null;
    return { headers: { Authorization: 'Bearer ' + (currentToken ?? viewing.token) }, keepalive: true, timeout: 5000 };
  }
}
