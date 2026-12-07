import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { AuthService } from '../../core/auth/auth.service';
import { LocaleService } from '../../core/i18n/locale.service';

/**
 * The seven walkthrough steps, in the order a new workspace meets them. Each
 * image is the manifest file named in the spec; the copy names the shipped
 * button labels, never a developer term.
 */
export const WALKTHROUGH = [
  { key: 'asset', image: '02-add-asset.png' },
  { key: 'device', image: '03-add-device.png' },
  { key: 'token', image: '04-token.png' },
  { key: 'rule', image: '05-rule.png' },
  { key: 'reading', image: '01-overview.png' },
  { key: 'alert', image: '06-alert.png' },
  { key: 'history', image: '07-history.png' },
] as const;

/**
 * P7 spec 03 (REV 3): the customer guide at `/how-it-works`.
 *
 * Anonymous and shell-less, like `/login` and `/signup`: a visitor must be able
 * to read the product before having an account, and a staff session has no
 * workspace to explain. The copy is customer-facing — no CLI, no broker, no
 * simulator — and every claim on it must be visible in the shipped UI.
 */
@Component({
  selector: 'app-how-it-works',
  imports: [RouterLink, TranslocoPipe],
  templateUrl: './how-it-works.html',
  styleUrl: './how-it-works.scss',
})
export class HowItWorksPage {
  readonly locale = inject(LocaleService);

  /**
   * The page is anonymous, but not amnesiac: a visitor who already holds a
   * session (the app restores it before the first navigation) is offered no
   * sign-in link. A staff session counts too — it is signed in.
   */
  readonly auth = inject(AuthService);

  /** The concept's three steps, in the order a new workspace meets them. */
  readonly steps = ['monitor', 'thresholds', 'visibility'] as const;

  /** The UI walkthrough: each step carries one real screenshot. */
  readonly walkthrough = WALKTHROUGH;

  /** Starter Kit contents (the BOM's Track A reference kit, without the optional reed switch). */
  readonly kitBox = ['board', 'probe', 'wires', 'power'] as const;

  /** What happens in the pilot setup session — we do it with the customer. */
  readonly kitSteps = ['device', 'wire', 'configure', 'reading'] as const;

  /** The three symptoms the kit sheet can honestly answer today. */
  readonly kitFixes = ['nolight', 'noreading', 'offline'] as const;

  /** Real questions the shipped screens raise, answered without a roadmap. */
  readonly faqs = [
    'alert',
    'delay',
    'offline',
    'assetDevice',
    'history',
    'hardware',
    'phone',
    'languages',
    'people',
    'token',
    'notifications',
    'verification',
  ] as const;
}
