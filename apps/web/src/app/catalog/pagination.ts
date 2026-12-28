import { Component, inject, input } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { map } from 'rxjs';

@Component({
  selector: 'app-pagination',
  imports: [RouterLink],
  template: `
    @let current = pageNumber();
    <nav class="pagination" aria-label="Pagination">
      @if (current > 1) {
        <a class="button secondary" [routerLink]="[]" queryParamsHandling="merge"
           [queryParams]="{ after: null, page: null }">First page</a>
      }
      <span class="page-number" aria-current="page">Page {{ current }}</span>
      @if (nextCursor(); as cursor) {
        <a class="button secondary" [routerLink]="[]" queryParamsHandling="merge"
           [queryParams]="{ after: cursor, page: current + 1 }">Next page</a>
      }
    </nav>
  `,
})
export class Pagination {
  readonly nextCursor = input.required<string | null>();
  protected readonly pageNumber = toSignal(inject(ActivatedRoute).queryParamMap.pipe(
    map(params => {
      if (!params.get('after')) return 1;
      const page = Number(params.get('page'));
      // shortcut: older cursor links lack a page number, display page 2 for those links.
      return Number.isSafeInteger(page) && page > 1 && page < Number.MAX_SAFE_INTEGER ? page : 2;
    }),
  ), { initialValue: 1 });
}
