import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { PLATFORM_ADMIN } from '../../core/auth/auth.models';
import { AuthService } from '../../core/auth/auth.service';
import { LocaleService } from '../../core/i18n/locale.service';
import { TenantService } from '../../core/tenant/tenant.service';
import { FeedbackButton } from '../feedback/feedback';

interface NavItem {
  path: string;
  key: string;
  /** Stroke-only SVG path data, rendered as one icon. */
  icons: readonly string[];
  /** Staff console area: a `platform_admin` with no tenant. */
  platformOnly?: boolean;
  /** Customer workspace area: needs a tenant, so a staff session never sees it. */
  tenantOnly?: boolean;
  /** Only "here", not "under here": /platform has its own children in the rail. */
  exact?: boolean;
}

const ROLE_KEYS: Readonly<Record<string, string>> = {
  viewer: 'roles.viewer',
  tenant_admin: 'roles.tenantAdmin',
  platform_admin: 'roles.platformAdmin',
};

/** The rail is a workspace preference, not session state: it survives reloads. */
const RAIL_KEY = 'nabd.sidebar.collapsed';

function readRail(): boolean {
  try {
    return localStorage.getItem(RAIL_KEY) === '1';
  } catch {
    return false; // storage can be blocked; the rail simply starts expanded
  }
}

@Component({
  selector: 'app-shell',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, TranslocoPipe, FeedbackButton],
  templateUrl: './shell.html',
  styleUrl: './shell.scss',
})
export class Shell implements OnInit {
  readonly auth = inject(AuthService);
  readonly locale = inject(LocaleService);
  readonly tenantName = inject(TenantService).name;

  private readonly tenants = inject(TenantService);
  private readonly router = inject(Router);

  readonly menuOpen = signal(false);
  readonly collapsed = signal(readRail());

  private readonly navItems: readonly NavItem[] = [
    {
      path: '/overview',
      key: 'nav.overview',
      tenantOnly: true,
      icons: ['M4 4h6.5v6.5H4Z', 'M13.5 4H20v6.5h-6.5Z', 'M4 13.5h6.5V20H4Z', 'M13.5 13.5H20V20h-6.5Z'],
    },
    {
      path: '/users',
      key: 'nav.users',
      tenantOnly: true,
      icons: ['M16 19v-1.5a4 4 0 0 0-4-4H7a4 4 0 0 0-4 4V19', 'M9.5 9.5a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7Z', 'M21 19v-1.5a4 4 0 0 0-3-3.87', 'M16 2.63a4 4 0 0 1 0 7.75'],
    },
    {
      path: '/assets',
      key: 'nav.assets',
      tenantOnly: true,
      icons: ['M12 3 3 8l9 5 9-5-9-5Z', 'M3 12.5 12 17.5l9-5', 'M3 16.5 12 21.5l9-5'],
    },
    {
      path: '/alerts',
      key: 'nav.alerts',
      tenantOnly: true,
      icons: ['M18 8.5a6 6 0 1 0-12 0c0 6.5-2.5 7.5-2.5 7.5h17S18 15 18 8.5Z', 'M13.7 19.5a2 2 0 0 1-3.4 0'],
    },
    {
      // P7 spec 03: customer education, not a workspace function — tenant only,
      // because a staff console has no customer workspace to explain and the
      // four-item staff rail is a pinned fact.
      path: '/how-it-works',
      key: 'nav.howItWorks',
      tenantOnly: true,
      icons: ['M12 6.5c-2.4-2-6-2.5-8.5-1.5v12c2.5-1 6.1-.5 8.5 1.5', 'M12 6.5c2.4-2 6-2.5 8.5-1.5v12c-2.5-1-6.1-.5-8.5 1.5', 'M12 6.5v12.5'],
    },
    {
      path: '/settings',
      key: 'nav.settings',
      tenantOnly: true,
      icons: ['M4 7h8', 'M16 7h4', 'M4 17h4', 'M12 17h8', 'M14 5a2 2 0 1 0 0 4 2 2 0 0 0 0-4Z', 'M8 15a2 2 0 1 0 0 4 2 2 0 0 0 0-4Z'],
    },
    {
      path: '/platform',
      key: 'nav.platform',
      platformOnly: true,
      exact: true,
      icons: ['M4 4.5h16v6H4Z', 'M4 13.5h16v6H4Z', 'M7.5 7.5h.01', 'M7.5 16.5h.01'],
    },
    {
      path: '/platform/users',
      key: 'nav.platformUsers',
      platformOnly: true,
      icons: ['M16 19v-1.5a4 4 0 0 0-4-4H7a4 4 0 0 0-4 4V19', 'M9.5 9.5a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7Z', 'M21 19v-1.5a4 4 0 0 0-3-3.87', 'M16 2.63a4 4 0 0 1 0 7.75'],
    },
    {
      path: '/platform/admins',
      key: 'nav.platformAdmins',
      platformOnly: true,
      icons: ['M12 3 4.5 6v6c0 4.5 3 7.5 7.5 9 4.5-1.5 7.5-4.5 7.5-9V6L12 3Z', 'm9 12 2 2 4-4'],
    },
    {
      path: '/platform/settings',
      key: 'nav.platformSettings',
      platformOnly: true,
      icons: ['M4 7h8', 'M16 7h4', 'M4 17h4', 'M12 17h8', 'M14 5a2 2 0 1 0 0 4 2 2 0 0 0 0-4Z', 'M8 15a2 2 0 1 0 0 4 2 2 0 0 0 0-4Z'],
    },
  ];

  /**
   * Realm-aware nav: a tenant page without a tenant is a dead request, and a
   * staff page without the role is a dead end. Every grant stays server-side.
   */
  readonly visibleNav = computed(() => {
    const user = this.auth.user();
    const isPlatformAdmin = user?.role === PLATFORM_ADMIN;
    const hasTenant = user?.tenantId != null;
    return this.navItems.filter(
      (item) => (!item.platformOnly || isPlatformAdmin) && (!item.tenantOnly || hasTenant),
    );
  });

  /** The brand returns to the realm's own home: staff have no customer overview. */
  readonly homePath = computed(() => {
    const user = this.auth.user();
    return user?.role === PLATFORM_ADMIN && user.tenantId === null ? '/platform' : '/overview';
  });

  readonly roleKey = computed(() => ROLE_KEYS[this.auth.user()?.role ?? ''] ?? 'roles.member');

  /** The server's name, else the email — never a blank identity line. */
  readonly displayName = computed(() => this.auth.user()?.displayName?.trim() || this.auth.user()?.email || '');

  /** Two-letter avatar from the name (or the email's local part); never blank. */
  readonly initials = computed(() => {
    const source = this.displayName();
    const local = source.includes('@')
      ? (source.split('@')[0] ?? '')
      : source;
    const cleaned = local.replace(/[^\p{L}\p{N}]+/gu, ' ').trim();
    const parts = cleaned.split(/\s+/).filter(Boolean);
    const text = parts.length > 1 ? `${parts[0][0]}${parts[1][0]}` : cleaned.slice(0, 2);
    return text.toUpperCase() || 'N';
  });

  ngOnInit(): void {
    // A staff session has no tenant: loading `/tenants/null` was a dead request on
    // every page load (spec 09b S7a). `if (user?.tenantId)` is the whole fix.
    const user = this.auth.user();
    if (user?.tenantId) this.tenants.load(user.tenantId).subscribe();
  }

  toggleMenu(): void {
    this.menuOpen.update((open) => !open);
  }

  toggleSidebar(): void {
    this.collapsed.update((value) => {
      const next = !value;
      try {
        localStorage.setItem(RAIL_KEY, next ? '1' : '0');
      } catch {
        // private mode: the rail still toggles for this view
      }
      return next;
    });
  }

  closeMenu(): void {
    this.menuOpen.set(false);
  }

  signOut(): void {
    this.auth.logout().subscribe(() => void this.router.navigate(['/login']));
  }
}
