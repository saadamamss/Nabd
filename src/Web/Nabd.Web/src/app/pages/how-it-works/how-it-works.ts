import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { LocaleService } from '../../core/i18n/locale.service';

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

  /** The concept's three steps, in the order a new workspace meets them. */
  readonly steps = ['monitor', 'thresholds', 'visibility'] as const;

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
