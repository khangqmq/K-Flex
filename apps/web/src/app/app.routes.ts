import { inject } from '@angular/core';
import { Router, Routes } from '@angular/router';
import { AuthPage } from './auth/auth-page';
import { AccountPage } from './auth/account-page';
import { SubscriptionPage } from './auth/subscription-page';
import { AccountEmailPage } from './auth/account-email-page';
import { PrivacyPage } from './auth/privacy-page';
import { CatalogPage } from './catalog/catalog-page';
import { MoviePage } from './catalog/movie-page';
import { SearchPage } from './catalog/search-page';
import { ProfilesPage } from './profiles/profiles-page';

export const routes: Routes = [
  { path: '', component: CatalogPage, title: 'K-Flex — Film catalog' },
  { path: 'movies', component: CatalogPage, title: 'Browse films — K-Flex' },
  { path: 'movies/:id', component: MoviePage, title: 'Film details — K-Flex' },
  { path: 'search', component: SearchPage, title: 'Search films — K-Flex' },
  { path: 'login', component: AuthPage, title: 'Log in — K-Flex' },
  { path: 'forgot-password', component: AccountEmailPage, title: 'Forgot password — K-Flex', data: { mode: 'forgot' } },
  { path: 'reset-password', component: AccountEmailPage, title: 'Reset password — K-Flex', data: { mode: 'reset' } },
  { path: 'verify-email', component: AccountEmailPage, title: 'Verify email — K-Flex', data: { mode: 'verify' } },
  { path: 'register', component: AuthPage, title: 'Create account — K-Flex', data: { registering: true } },
  { path: 'profiles', component: ProfilesPage, title: 'Hồ sơ — K-Flex' },
  { path: 'account/subscription', component: SubscriptionPage, title: 'Gói đăng ký — K-Flex' },
  { path: 'account', component: AccountPage, title: 'Tổng quan tài khoản — K-Flex' },
  { path: 'premium', pathMatch: 'full', redirectTo: ({ queryParams }) =>
    inject(Router).createUrlTree(['/account/subscription'], { queryParams }) },
  { path: 'privacy', component: PrivacyPage, title: 'Privacy — K-Flex' },
  { path: '**', redirectTo: '' },
];
