import { Component, computed, input, linkedSignal, ChangeDetectionStrategy } from '@angular/core';

/**
 * A service's logo, or an initial-letter fallback when there is none or it fails to load. The logo is decorative (`alt=""`):
 * the service name is always rendered as adjacent text.
 */
@Component({
  selector: 'app-service-logo',
  host: { class: 'inline-flex flex-none align-middle' },
  changeDetection: ChangeDetectionStrategy.Eager,
  template: `
    @if (logoUrl() && !failed()) {
      <img class="object-contain rounded-sm" [src]="logoUrl()" alt="" loading="lazy" [attr.width]="size()" [attr.height]="size()" (error)="failed.set(true)" />
    } @else {
      <span class="inline-flex items-center justify-center rounded-sm bg-base-200 text-primary font-semibold leading-none" aria-hidden="true" [style.width.px]="size()" [style.height.px]="size()" [style.font-size.px]="size() * 0.55">{{ initial() }}</span>
    }
  `,
})
export class ServiceLogo {
  readonly name = input.required<string>();
  readonly logoUrl = input<string | null>(null);
  readonly size = input(24);

  /** Set when the image fails to load; reset whenever the URL changes. */
  readonly failed = linkedSignal<string | null, boolean>({ source: this.logoUrl, computation: () => false });

  /** The first letter, grapheme-safe for emoji and non-Latin names; '?' for an empty name. */
  readonly initial = computed(() => (Array.from(this.name().trim())[0] ?? '?').toLocaleUpperCase());
}
