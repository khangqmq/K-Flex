import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { App } from './app';
import { routes } from './app.routes';
import { AuthSession } from './auth/auth-session';
import { ProfilesApi } from './profiles/profiles-api';

describe('App', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
  });

  it('should create the app', () => {
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    expect(app).toBeTruthy();
  });

  it('uploads an admin video directly as file bytes and displays the processing status', async () => {
    const harness = await RouterTestingHarness.create('/movies/film');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/refresh').flush({ accessToken: 'admin-token', expiresIn: 600, accountId: 'a', role: 'admin' });
    http.expectOne('/api/catalog/movies/film').flush({
      movie: { id: 'film', title: 'A film' }, genres: [], countries: [],
    });
    await harness.fixture.whenStable();
    const page = harness.routeNativeElement!;
    const file = new File(['video'], 'film.mp4', { type: 'video/mp4' });
    const input = page.querySelector<HTMLInputElement>('input[type=file]')!;
    Object.defineProperty(input, 'files', { value: [file] });
    input.form!.dispatchEvent(new Event('submit', { cancelable: true }));

    const start = http.expectOne('/api/admin/media/movies/film/uploads');
    expect(start.request.body).toEqual({ sizeBytes: file.size });
    expect(start.request.headers.get('Authorization')).toBe('Bearer admin-token');
    const uploadUrl = 'https://uploads.example/film.mp4?signature=temporary';
    start.flush({ assetId: 'asset', uploadUrl, contentType: 'application/octet-stream' });
    await Promise.resolve();
    const upload = http.expectOne(uploadUrl);
    expect(upload.request.method).toBe('PUT');
    expect(upload.request.body).toBe(file);
    expect(upload.request.headers.get('Content-Type')).toBe('application/octet-stream');
    expect(upload.request.headers.has('Authorization')).toBe(false);
    upload.flush(null);
    await Promise.resolve();
    http.expectOne('/api/admin/media/uploads/asset/complete').flush(null);
    await Promise.resolve();
    http.expectOne('/api/admin/media/uploads/asset').flush({ state: 'ready' });
    await harness.fixture.whenStable();
    expect(page.textContent).toContain('Video ready');
    http.verify();
  });

  it('shows the Premium sandbox banner and refreshes after cancellation', async () => {
    const harness = await RouterTestingHarness.create('/account/subscription');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/refresh').flush({ accessToken: 'token', expiresIn: 600, accountId: 'a', role: 'viewer' });
    await vi.waitFor(() => {
      harness.detectChanges();
      http.expectOne('/api/auth/me').flush({ emailVerified: true });
    });
    http.expectOne('/api/billing/subscription').flush({
      status: 'active', paidThroughAt: '2027-01-01T00:00:00Z', premium: true, checkoutAvailable: true,
    });
    await harness.fixture.whenStable();
    const page = harness.routeNativeElement!;
    expect(page.textContent).toContain('4242 4242 4242 4242');
    const cancel = Array.from(page.querySelectorAll('button')).find(button => button.textContent?.includes('Hủy Premium'))!;
    cancel.click();
    http.expectOne('/api/billing/cancel').flush(null, { status: 204, statusText: 'No Content' });
    await Promise.resolve();
    await vi.waitFor(() => {
      harness.detectChanges();
      http.expectOne('/api/billing/subscription').flush({
        status: 'cancel_at_period_end', paidThroughAt: '2027-01-01T00:00:00Z', premium: true, checkoutAvailable: false,
      });
    });
    await harness.fixture.whenStable();
    expect(page.textContent).toContain('Bạn vẫn dùng được Premium đến');
    http.verify();
  });

  it('keeps checkout disabled until email is verified and awaits the payment webhook on return', async () => {
    const harness = await RouterTestingHarness.create('/premium?checkout=success');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/refresh').flush({ accessToken: 'token', expiresIn: 600, accountId: 'a', role: 'viewer' });
    await vi.waitFor(() => {
      harness.detectChanges();
      http.expectOne('/api/auth/me').flush({ emailVerified: false });
    });
    http.expectOne('/api/billing/subscription').flush({
      status: 'pending', paidThroughAt: null, premium: false, checkoutAvailable: true,
    });
    await harness.fixture.whenStable();
    const page = harness.routeNativeElement!;
    expect(page.querySelector('a[aria-current="page"]')?.getAttribute('href')).toBe('/account/subscription');
    expect(page.textContent).toContain('Đang chờ xác nhận thanh toán');
    expect(page.textContent).toContain('Xác thực email');
    const upgrade = Array.from(page.querySelectorAll('button')).find(button => button.textContent?.includes('Nâng cấp Premium'))!;
    expect(upgrade.disabled).toBe(true);
    upgrade.click();
    http.expectNone('/api/billing/checkout');
    http.verify();
  });

  it('links from the account settings without loading billing details there', async () => {
    const harness = await RouterTestingHarness.create('/account');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/refresh').flush({ accessToken: 'token', expiresIn: 600, accountId: 'a', role: 'viewer' });
    await vi.waitFor(() => {
      harness.detectChanges();
      http.expectOne('/api/auth/me').flush({ emailVerified: true });
    });
    await harness.fixture.whenStable();
    const page = harness.routeNativeElement!;
    expect(page.querySelector('a[href="/account/subscription"]')).not.toBeNull();
    expect(page.querySelector('h1')?.textContent).toBe('Tổng quan tài khoản');
    expect(page.querySelector('.account-nav a[aria-current="page"]')?.getAttribute('href')).toBe('/account');
    expect(page.textContent).toContain('Xóa tài khoản');
    http.expectNone('/api/billing/subscription');
    http.verify();
  });

  it('resumes HLS playback and saves progress before releasing the viewing session', async () => {
    const canPlay = vi.spyOn(HTMLMediaElement.prototype, 'canPlayType').mockReturnValue('probably');
    const play = vi.spyOn(HTMLMediaElement.prototype, 'play').mockResolvedValue(undefined);
    const pause = vi.spyOn(HTMLMediaElement.prototype, 'pause').mockImplementation(() => {});
    const load = vi.spyOn(HTMLMediaElement.prototype, 'load').mockImplementation(() => {});
    const interval = vi.spyOn(window, 'setInterval');
    try {
      const harness = await RouterTestingHarness.create('/movies/film');
      const http = TestBed.inject(HttpTestingController);
      http.expectOne('/api/auth/refresh').flush({ accessToken: 'token', expiresIn: 600, accountId: 'a', role: 'viewer' });
      http.expectOne('/api/catalog/movies/film').flush({
        movie: { id: 'film', title: 'A film' }, genres: [], countries: [],
      });
      await harness.fixture.whenStable();
      TestBed.inject(ProfilesApi).select({ id: 'profile', name: 'Viewer' });
      harness.detectChanges();
      const page = harness.routeNativeElement!;
      Array.from(page.querySelectorAll('button')).find(button => button.textContent?.includes('Watch film'))!.click();

      const start = http.expectOne('/api/playback/movies/film/sessions');
      expect(start.request.body.profileId).toBe('profile');
      expect(start.request.body.deviceId).toMatch(/^[\da-f-]{36}$/);
      start.flush({ sessionId: 'secret', playlistUrl: '/api/playback/media/secret/master.m3u8', positionMs: 42000 });
      await harness.fixture.whenStable();
      const video = page.querySelector('video')!;
      expect(video.getAttribute('src')).toBe('/api/playback/media/secret/master.m3u8');
      video.dispatchEvent(new Event('loadedmetadata'));
      expect(video.currentTime).toBe(42);
      const heartbeat = interval.mock.calls.find(([, delay]) => delay === 10000)?.[0] as () => void;
      expect(heartbeat).toBeTypeOf('function');
      video.currentTime = 49;
      heartbeat();
      const heartbeatReport = http.expectOne('/api/playback/sessions/secret/progress');
      expect(heartbeatReport.request.body).toEqual({ positionMs: 49000, sequence: 1, completed: false });
      heartbeatReport.flush(null);
      video.currentTime = 50;
      Array.from(page.querySelectorAll('button')).find(button => button.textContent?.includes('Close player'))!.click();
      const report = http.expectOne('/api/playback/sessions/secret/progress');
      expect(report.request.body).toEqual({ positionMs: 50000, sequence: 2, completed: false });
      report.flush(null);
      await Promise.resolve();
      await Promise.resolve();
      const release = http.expectOne('/api/playback/sessions/secret');
      expect(release.request.method).toBe('DELETE');
      release.flush(null);
      http.verify();
    } finally {
      canPlay.mockRestore();
      play.mockRestore();
      pause.mockRestore();
      load.mockRestore();
      interval.mockRestore();
    }
  });

  it('distinguishes restricted playback from unavailable video and keeps the trailer accessible', async () => {
    const harness = await RouterTestingHarness.create('/movies/film');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/refresh').flush({ accessToken: 'token', expiresIn: 600, accountId: 'a', role: 'viewer' });
    http.expectOne('/api/catalog/movies/film').flush({
      movie: { id: 'film', title: 'A film' }, genres: [], countries: [], trailerUrl: 'https://example.com/trailer',
    });
    await harness.fixture.whenStable();
    TestBed.inject(ProfilesApi).select({ id: 'profile', name: 'Viewer' });
    harness.detectChanges();
    const page = harness.routeNativeElement!;
    const watch = Array.from(page.querySelectorAll('button')).find(button => button.textContent?.includes('Watch film'))!;
    watch.click();
    http.expectOne('/api/playback/movies/film/sessions').flush(null, { status: 403, statusText: 'Forbidden' });
    await harness.fixture.whenStable();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('active Premium subscription');
    expect(page.querySelector('a[href="/account/subscription"]')?.textContent).toContain('Manage Premium');
    expect(page.querySelector('a[href="https://example.com/trailer"]')).toBeTruthy();

    watch.click();
    http.expectOne('/api/playback/movies/film/sessions').flush(null, { status: 409, statusText: 'Conflict' });
    await harness.fixture.whenStable();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('Two devices are already watching');
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('wait for its session to expire');
    expect(page.querySelector('a[href="/account/subscription"]')).toBeNull();

    watch.click();
    http.expectOne('/api/playback/movies/film/sessions').flush(null, { status: 404, statusText: 'Not Found' });
    await harness.fixture.whenStable();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('video is unavailable');
    expect(page.querySelector('a[href="/account/subscription"]')).toBeNull();
    http.verify();
  });

  it('renders featured films and collections from the catalog API', async () => {
    const harness = await RouterTestingHarness.create('/');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/refresh').flush(null, { status: 401, statusText: 'Unauthorized' });
    http.expectOne('/api/catalog/home').flush({
      genres: [{ slug: 'fantasy', name: 'Fantasy' }],
      rows: [{
        slug: 'featured',
        title: 'Featured films',
        movies: [{ id: 'movie-id', title: 'Sintel', overview: 'A film.', releaseYear: 2010 }]
      }]
    });
    harness.detectChanges();
    const page = harness.routeNativeElement!;
    expect(page.querySelector('h1')?.textContent).toBe('Sintel');
    expect(page.querySelector('h2')?.textContent).toBe('Featured films');
    expect(page.querySelector('a[href="/movies?genre=fantasy"]')?.textContent?.trim()).toBe('Fantasy');
    http.verify();
  });

  it('loads recommendations for the active profile after the public home and hides a failed row', async () => {
    const profiles = TestBed.inject(ProfilesApi);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/refresh').flush({ accessToken: 'token', expiresIn: 600, accountId: 'a', role: 'viewer' });
    await Promise.resolve();
    profiles.select({ id: 'first', name: 'First' });
    const harness = await RouterTestingHarness.create('/');
    harness.detectChanges();
    http.expectNone('/api/profiles/first/recommendations');

    http.expectOne('/api/catalog/home').flush({
      genres: [],
      rows: [{ slug: 'featured', title: 'Featured films', movies: [{ id: 'featured', title: 'Sintel' }] }],
    });
    harness.detectChanges();
    await harness.fixture.whenStable();
    const page = harness.routeNativeElement!;
    expect(page.querySelector('h1')?.textContent).toBe('Sintel');
    expect(page.textContent).not.toContain('You may like this');
    const first = http.expectOne('/api/profiles/first/recommendations');
    expect(first.request.headers.get('Authorization')).toBe('Bearer token');
    first.flush([{ id: 'suggested', title: 'Big Buck Bunny', reason: 'Because you watched Sintel' }]);
    await harness.fixture.whenStable();
    expect(page.textContent).toContain('You may like this');
    expect(page.querySelector('a[href="/movies/suggested"]')?.textContent).toContain('Because you watched Sintel');

    profiles.select({ id: 'second', name: 'Second' });
    harness.detectChanges();
    await harness.fixture.whenStable();
    http.expectOne('/api/profiles/second/recommendations').flush(null, { status: 503, statusText: 'Unavailable' });
    await harness.fixture.whenStable();
    expect(page.textContent).not.toContain('You may like this');
    expect(page.querySelector('h1')?.textContent).toBe('Sintel');
    http.expectNone('/api/catalog/home');
    http.verify();
  });

  it('shows search results from the API with a link to the next page', async () => {
    const harness = await RouterTestingHarness.create('/search?q=sintle');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/search?q=sintle').flush({
      items: [{ id: 'movie-id', title: 'Sintel', releaseYear: 2010, posterPath: null }],
      nextCursor: 'test-cursor',
    });
    harness.detectChanges();
    const page = harness.routeNativeElement!;
    expect(page.querySelector('a[href="/movies/movie-id"]')?.textContent).toContain('Sintel');
    expect(page.querySelector('.pagination [aria-current="page"]')?.textContent?.trim()).toBe('Page 1');
    const nextLink = page.querySelector('.pagination a');
    expect(nextLink?.textContent).toContain('Next page');
    const nextUrl = new URL(nextLink!.getAttribute('href')!, 'http://localhost');
    expect(nextUrl.pathname).toBe('/search');
    expect(nextUrl.searchParams.get('q')).toBe('sintle');
    expect(nextUrl.searchParams.get('after')).toBe('test-cursor');
    expect(nextUrl.searchParams.get('page')).toBe('2');
    http.verify();
  });

  it('suggests movies from one letter and discards results for the previous input', async () => {
    vi.useFakeTimers();
    try {
      const fixture = TestBed.createComponent(App);
      fixture.detectChanges();
      const page = fixture.nativeElement as HTMLElement;
      const input = page.querySelector('input')!;
      const type = (value: string) => {
        input.value = value;
        input.dispatchEvent(new Event('input', { bubbles: true }));
        fixture.detectChanges();
      };
      const http = TestBed.inject(HttpTestingController);
      http.expectOne('/api/auth/refresh').flush(null, { status: 401, statusText: 'Unauthorized' });
      type('s');
      await vi.advanceTimersByTimeAsync(120);
      const initial = http.expectOne('/api/search/suggestions?q=s');
      type('sp');
      await vi.advanceTimersByTimeAsync(120);
      expect(initial.cancelled).toBe(true);
      http.expectOne('/api/search/suggestions?q=sp').flush([
        { id: 'spring', title: 'Spring', releaseYear: 2019, posterPath: null },
      ]);
      fixture.detectChanges();
      expect(page.querySelector('[role="option"]')?.textContent).toContain('Spring');
      expect(input.getAttribute('aria-expanded')).toBe('true');
      input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
      fixture.detectChanges();
      expect(page.querySelector('[role="listbox"]')).toBeNull();
      http.verify();
    } finally {
      vi.useRealTimers();
    }
  });

  it('switches profiles from the header and closes the popup with Escape', async () => {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/refresh').flush({ accessToken: 'access', expiresIn: 600, accountId: 'a' });
    await Promise.resolve();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const trigger = page.querySelector<HTMLButtonElement>('button.profile-trigger');
    expect(trigger?.textContent).toContain('Profiles');
    trigger!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    const request = http.expectOne('/api/profiles');
    expect(request.request.headers.get('Authorization')).toBe('Bearer access');
    request.flush([{ id: 'first', name: 'Khánh' }, { id: 'second', name: 'Minh' }]);
    fixture.detectChanges();
    expect(trigger?.getAttribute('aria-expanded')).toBe('true');
    expect(page.querySelector('.profile-popup a[href="/profiles"]')?.textContent).toContain('Manage profiles');
    page.querySelectorAll<HTMLButtonElement>('.profile-option')[1].click();
    fixture.detectChanges();
    expect(trigger?.textContent).toContain('Minh');
    expect(trigger?.getAttribute('aria-expanded')).toBe('false');

    trigger!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    http.expectOne('/api/profiles').flush([{ id: 'second', name: 'Minh' }]);
    fixture.detectChanges();
    expect(page.querySelector('.profile-option[aria-pressed="true"]')?.textContent).toContain('Minh');
    trigger!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();
    expect(page.querySelector('.profile-popup')).toBeNull();

    trigger!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    http.expectOne('/api/profiles').flush([]);
    fixture.detectChanges();
    const logout = page.querySelector<HTMLButtonElement>('.profile-popup .profile-signout');
    expect(logout).toBeTruthy();
    logout!.click();
    http.expectOne('/api/auth/logout').flush(null, { status: 204, statusText: 'No Content' });
    await Promise.resolve();
    fixture.detectChanges();
    expect(page.querySelector('a[href="/login"]')?.textContent).toBe('Log in');
    http.verify();
  });

  it('retries restoring a remembered session after a temporary server failure', async () => {
    vi.useFakeTimers();
    try {
      const fixture = TestBed.createComponent(App);
      const http = TestBed.inject(HttpTestingController);
      http.expectOne('/api/auth/refresh').flush(null, { status: 503, statusText: 'Unavailable' });
      await vi.advanceTimersByTimeAsync(10_000);
      http.expectOne('/api/auth/refresh').flush({ accessToken: 'restored', expiresIn: 600, accountId: 'a' });
      await Promise.resolve();
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('.profile-trigger')).toBeTruthy();
      http.verify();
    } finally {
      vi.useRealTimers();
    }
  });

  it('submits the profile with registration and shows the generic next step', async () => {
    const harness = await RouterTestingHarness.create('/register');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/refresh').flush(null, { status: 401, statusText: 'Unauthorized' });
    await harness.fixture.whenStable();
    const page = harness.routeNativeElement!;
    page.querySelector<HTMLInputElement>('input[name="email"]')!.value = 'viewer@example.com';
    page.querySelector<HTMLInputElement>('input[name="password"]')!.value = 'a long password';
    page.querySelector<HTMLInputElement>('input[name="profileName"]')!.value = 'Viewer';
    page.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    const request = http.expectOne('/api/auth/register');
    expect(request.request.body).toEqual({
      email: 'viewer@example.com', password: 'a long password', profileName: 'Viewer',
    });
    request.flush({ message: 'If registration can proceed, you can now try logging in.' },
      { status: 202, statusText: 'Accepted' });
    await harness.fixture.whenStable();
    expect(page.querySelector('[role="status"]')?.textContent).toContain('you can now try logging in');
    http.verify();
  });

  it('uses the verification fragment only after the user confirms', async () => {
    const token = 'AB'.repeat(32);
    const harness = await RouterTestingHarness.create('/verify-email#' + token);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/auth/refresh').flush(null, { status: 401, statusText: 'Unauthorized' });
    http.expectNone('/api/auth/verify-email');
    const page = harness.routeNativeElement!;
    page.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    const verification = http.expectOne('/api/auth/verify-email');
    expect(verification.request.method).toBe('POST');
    expect(verification.request.body).toEqual({ token });
    verification.flush(null, { status: 204, statusText: 'No Content' });
    await harness.fixture.whenStable();
    expect(page.querySelector('[role="status"]')?.textContent).toContain('Your email is verified');
    http.verify();
  });

  it('rechecks the browser session after reset even if a refresh was in flight', async () => {
    const token = 'CD'.repeat(32);
    const harness = await RouterTestingHarness.create('/reset-password#' + token);
    const http = TestBed.inject(HttpTestingController);
    const initial = http.expectOne('/api/auth/refresh');
    const page = harness.routeNativeElement!;
    page.querySelector<HTMLInputElement>('input[name="password"]')!.value = 'replacement password';
    page.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    const reset = http.expectOne('/api/auth/reset-password');
    expect(reset.request.body).toEqual({ token, password: 'replacement password' });
    reset.flush(null, { status: 204, statusText: 'No Content' });
    initial.flush({ accessToken: 'revoked', expiresIn: 600, accountId: 'a', role: 'viewer' });
    await vi.waitFor(() => {
      http.expectOne('/api/auth/refresh').flush(null, { status: 401, statusText: 'Unauthorized' });
    });
    await vi.waitFor(() => {
      harness.detectChanges();
      expect(TestBed.inject(AuthSession).accessToken()).toBeNull();
      expect(page.querySelector('[role="status"]')?.textContent ?? '').toContain('Your password has been reset');
    });
    http.verify();
  });

  it('switches My List and Continue Watching together when choosing a different profile', async () => {
    const harness = await RouterTestingHarness.create('/profiles');
    const http = TestBed.inject(HttpTestingController);
    const render = async () => {
      await Promise.resolve();
      harness.detectChanges();
      await harness.fixture.whenStable();
    };
    http.expectOne('/api/auth/refresh').flush({ accessToken: 'session', expiresIn: 600, accountId: 'a' });
    await render();
    const request = http.expectOne('/api/profiles');
    expect(request.request.headers.get('Authorization')).toBe('Bearer session');
    request.flush([{ id: 'one', name: 'First' }, { id: 'two', name: 'Second' }]);
    await render();
    const page = harness.routeNativeElement!;
    expect(page.querySelector('h1')?.textContent).toBe('Hồ sơ');
    expect(page.querySelector('.account-nav a[aria-current="page"]')?.getAttribute('href')).toBe('/profiles');
    const choices = page.querySelectorAll<HTMLButtonElement>('.profile-cards li > button');
    choices[0].click();
    await render();
    http.expectOne('/api/profiles/one/my-list').flush({
      items: [{ id: 'film', title: 'First profile film', posterPath: null }], nextCursor: null,
    });
    http.expectOne('/api/profiles/one/continue-watching').flush({ items: [], nextCursor: null });
    await render();
    expect(page.textContent).toContain('First profile film');

    choices[1].click();
    await render();
    expect(page.textContent).not.toContain('First profile film');
    http.expectOne('/api/profiles/two/my-list').flush({ items: [], nextCursor: null });
    http.expectOne('/api/profiles/two/continue-watching').flush({
      items: [{ id: 'other-film', title: 'Second profile film', positionMs: 90000, posterPath: null }], nextCursor: null,
    });
    await render();
    expect(page.textContent).toContain('Second profile film');
    expect(page.textContent).toContain('Watched 1:30');

    const switched = TestBed.inject(AuthSession).login('other@example.com', 'password', false);
    http.expectOne('/api/auth/login').flush({ accessToken: 'other-session', expiresIn: 600, accountId: 'b' });
    await switched;
    await render();
    expect(page.textContent).not.toContain('Second profile film');
    expect(page.querySelector('.profile-cards')).toBeNull();
    http.expectOne('/api/profiles').flush([{ id: 'three', name: 'Other account' }]);
    await render();
    expect(page.textContent).toContain('Other account');
    http.verify();
  });

  it('keeps the selected movie type, country and year on the next page', async () => {
    const harness = await RouterTestingHarness.create('/movies?type=series&country=NL&year=2013&after=previous-cursor&page=2');
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/catalog/filters').flush({
      genres: [], countries: [{ code: 'NL', name: 'Netherlands' }], years: [2013, 2019],
    });
    http.expectOne('/api/catalog/movies?type=series&country=NL&year=2013&after=previous-cursor').flush({
      items: [{ id: 'movie-id', title: 'Caminandes', releaseYear: 2013, posterPath: null }],
      nextCursor: 'test-cursor',
    });
    harness.detectChanges();
    const page = harness.routeNativeElement!;
    expect(page.querySelector('h1')?.textContent).toBe('Series');
    expect(Array.from(page.querySelectorAll('select'), select => select.value)).toEqual(['NL', '2013']);
    expect(page.querySelector('.pagination [aria-current="page"]')?.textContent?.trim()).toBe('Page 2');
    const links = page.querySelectorAll<HTMLAnchorElement>('.pagination a');
    const first = new URL(links[0].href);
    expect(Object.fromEntries(first.searchParams)).toEqual({ type: 'series', country: 'NL', year: '2013' });
    const next = new URL(links[1].href);
    expect(Object.fromEntries(next.searchParams)).toEqual({
      type: 'series', country: 'NL', year: '2013', after: 'test-cursor', page: '3',
    });
    http.verify();
  });
});
