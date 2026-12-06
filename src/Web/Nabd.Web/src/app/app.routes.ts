import { Routes } from '@angular/router';
import { authGuard } from './core/auth/auth.guard';
import { platformGuard } from './core/auth/platform.guard';
import { Shell } from './layout/shell/shell';
import { LoginPage } from './pages/login/login';
import { SignupPage } from './pages/signup/signup';
import { HowItWorksPage } from './pages/how-it-works/how-it-works';
import { ForgotPasswordPage } from './pages/forgot-password/forgot-password';
import { ResetPasswordPage } from './pages/reset-password/reset-password';
import { AccountPage } from './pages/settings/account';
import { NotificationsPage } from './pages/settings/notifications/notifications';
import { PlatformPage } from './pages/platform/platform';
import { PlatformUsersPage } from './pages/platform-users/platform-users';
import { PlatformAdminsPage } from './pages/platform-admins/platform-admins';
import { PlatformSettingsPage } from './pages/platform-settings/platform-settings';
import { PlatformFeedbackPage } from './pages/platform/platform-feedback';
import { UsersPage } from './pages/users/users';
import { AssetsPage } from './pages/assets/assets';
import { DevicesPage } from './pages/devices/devices';
import { RulesPage } from './pages/rules/rules';
import { DashboardPage } from './pages/dashboard/dashboard';
import { AlertsPage } from './pages/alerts/alerts';
import { AlertDetailPage } from './pages/alerts/alert-detail';

export const routes: Routes = [
  { path: 'login', component: LoginPage },
  // P5 spec 07: anonymous, like the sign-in door it hangs off.
  { path: 'forgot-password', component: ForgotPasswordPage },
  // The mailed link's landing page; the token is a path segment (A1).
  { path: 'reset-password/:token', component: ResetPasswordPage },
  // P7 spec 01: the landing's CTA. Anonymous, no guard, no shell — the first
  // screen a stranger sees must not depend on a session they do not have.
  { path: 'signup', component: SignupPage },
  // P7 spec 03 (REV 3): the customer guide. Public like signup — a visitor must
  // be able to read the product before owning an account.
  { path: 'how-it-works', component: HowItWorksPage },
  {
    path: '',
    component: Shell,
    canActivate: [authGuard],
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'overview' },
      // P5 spec 03: the overview IS the live dashboard (FR-40).
      { path: 'overview', component: DashboardPage },
      { path: 'users', component: UsersPage },
      { path: 'assets', component: AssetsPage },
      { path: 'assets/:assetId/devices', component: DevicesPage },
      // P5 spec 04: the chart library must not enter the initial bundle (C9).
      {
        path: 'assets/:assetId/history',
        loadComponent: () =>
          import('./pages/asset-history/asset-history').then((m) => m.AssetHistoryPage),
      },
      { path: 'devices/:deviceId/rules', component: RulesPage },
      // P5 spec 05: the alert feed (FR-42) and one alert's evidence.
      { path: 'alerts', component: AlertsPage },
      { path: 'alerts/:alertId', component: AlertDetailPage },
      // P5 spec 07: settings exists now, starting with the account page (C5).
      { path: 'settings', pathMatch: 'full', redirectTo: 'settings/account' },
      { path: 'settings/account', component: AccountPage },
      // P5 spec 08: the user's own Telegram channel (FR-38), all roles.
      { path: 'settings/notifications', component: NotificationsPage },
      // P5 spec 09: the fleet console replaced the stub — route + guard were 01's.
      {
        path: 'platform',
        component: PlatformPage,
        canActivate: [platformGuard],
      },
      // P5 spec 09b S7b: the fleet-wide customer accounts, over S4's doors.
      {
        path: 'platform/users',
        component: PlatformUsersPage,
        canActivate: [platformGuard],
      },
      // P5 spec 09b S7c: the staff accounts and the staff realm's own settings.
      {
        path: 'platform/admins',
        component: PlatformAdminsPage,
        canActivate: [platformGuard],
      },
      {
        path: 'platform/settings',
        component: PlatformSettingsPage,
        canActivate: [platformGuard],
      },
      // P5 spec 09 S3 (`D-fb-screen`): the owner's read over spec 06's door.
      {
        path: 'platform/feedback',
        component: PlatformFeedbackPage,
        canActivate: [platformGuard],
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
