import { Component, input } from '@angular/core';
import { IsActiveMatchOptions, RouterLink, RouterLinkActive } from '@angular/router';

@Component({
  selector: 'app-account-layout',
  imports: [RouterLink, RouterLinkActive],
  template: `
    <section class="account-shell">
      <div class="content layout">
        <nav class="account-nav" aria-label="Điều hướng tài khoản">
          <a class="return" routerLink="/"><span aria-hidden="true">←</span> Về trang chủ</a>
          <div class="nav-links">
            @for (link of links; track link.path) {
              <a [routerLink]="link.path" routerLinkActive="selected" [routerLinkActiveOptions]="match"
                 ariaCurrentWhenActive="page">{{ link.label }}</a>
            }
          </div>
        </nav>
        <div class="account-details">
          <h1>{{ heading() }}</h1>
          <ng-content />
        </div>
      </div>
    </section>
  `,
})
export class AccountLayout {
  readonly heading = input.required<string>();
  protected readonly links = [
    { path: '/account', label: 'Tổng quan tài khoản' },
    { path: '/account/subscription', label: 'Gói đăng ký' },
    { path: '/profiles', label: 'Hồ sơ' },
  ];
  protected readonly match: IsActiveMatchOptions = {
    paths: 'exact', queryParams: 'ignored', matrixParams: 'ignored', fragment: 'ignored',
  };
}
